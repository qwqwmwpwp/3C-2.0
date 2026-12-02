using System;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;
using UnityEngine.Playables;

// 在基础动画求值后，用两脚各自探得的地面高差驱动腿部约束。
[DisallowMultipleComponent]
[RequireComponent(typeof(Player), typeof(RigBuilder))]
public sealed class FootHeightRigDriver : MonoBehaviour
{
    private const float HeightTolerance = 0.0005f; // 世界单位为米，忽略平地探测中的浮点残差。

    // 将一条腿的脚踝约束与用于定位脚掌的趾根配对。
    [Serializable]
    private struct Foot
    {
        public TwoBoneIKConstraint constraint;
        public Transform toes;
        [NonSerialized] public AnimationScriptPlayable goalInput;
        [NonSerialized] public RigLayer layer;
        [NonSerialized] public Quaternion animatedRotation;
        [NonSerialized] public FootRigPoseOutput.LegPose solvedPose;
        [NonSerialized] public bool needsPose;

        public bool IsValid => constraint != null && constraint.IsValid() && toes != null;

        // 在约束前插入目标输入作业，并复用该腿求解器已经绑定的权重句柄。
        public Playable BindInput(PlayableGraph graph, Playable upstream, Animator animator,
            RigLayer rigLayer, TwoBoneIKConstraintJob solver)
        {
            layer = rigLayer;
            var job = new FootGoalJob
            {
                target = ReadWriteTransformHandle.Bind(animator, constraint.data.target),
                weightHandle = solver.jobWeight,
                positionWeightHandle = solver.targetPositionWeight
            };
            goalInput = AnimationScriptPlayable.Create(graph, job);
            goalInput.AddInput(upstream, 0, 1f);
            return goalInput;
        }
    }

    // 把主线程计算的本帧目标写入当前动画流，供下游的双骨约束立即读取。
    private struct FootGoalJob : IAnimationJob
    {
        public ReadWriteTransformHandle target;
        public FloatProperty weightHandle;
        public FloatProperty positionWeightHandle;
        public Vector3 position;
        public float weight;
        public float positionWeight;

        // 写入世界位置与求解权重，避免同帧第二次采样沿用首次同步时的值。
        public void ProcessAnimation(AnimationStream stream)
        {
            target.SetPosition(stream, position);
            weightHandle.Set(stream, weight);
            positionWeightHandle.Set(stream, positionWeight);
        }

        // 根运动交给基础动画处理。
        public void ProcessRootMotion(AnimationStream stream) { }
    }

    [SerializeField] private Foot leftFoot;
    [SerializeField] private Foot rightFoot;
    [SerializeField] private float solePlaneOffset; // 相对角色原点的世界竖直偏移，单位为米。
    [SerializeField, Min(0f)] private float probeAbove = 0.25f;
    [SerializeField, Min(0f)] private float probeBelow = 0.25f;
    [SerializeField] private LayerMask groundLayers = Physics.DefaultRaycastLayers;

    private GroundMovementMotor motor;
    private int solvedFrame = -1;
    private RaycastHit[] hits = new RaycastHit[8]; // 两脚顺序复用，命中数达到容量时扩容。

    // 将包生成的同步与约束作业串接在基础姿势之后，交给播放器的同一个输出。
    internal RigBuilder BindToGraph(PlayableGraph graph, Playable basePose, out FootRigPoseOutput poseOutput)
    {
        poseOutput = null;
        Playable constrainedPose = basePose;
        RigBuilder rigBuilder = GetComponent<RigBuilder>();
        motor = GetComponent<GroundMovementMotor>();
        rigBuilder.enabled = false;
        int firstRigOutput = graph.GetOutputCount();
        if (!leftFoot.IsValid || !rightFoot.IsValid || !rigBuilder.Build(graph))
        {
            Debug.LogError("脚部高度约束初始化失败，请检查双腿、趾根与 Rig 层绑定。", this);
            return null;
        }
        // RigBuilder 按同步、约束层的顺序生成各自的输出；保留作业并明确连接它们的输入。
        int outputCount = graph.GetOutputCount();
        for (int i = firstRigOutput; i < outputCount; i++)
        {
            Playable tail = graph.GetOutput(i).GetSourcePlayable();
            Playable head = tail;
            while (head.GetInputCount() > 0 && head.GetInput(0).IsValid())
                head = head.GetInput(0);
            head.AddInput(constrainedPose, 0, 1f);
            constrainedPose = tail;
            if (i == firstRigOutput)
                constrainedPose = AppendGoalInputs(graph, constrainedPose, rigBuilder);
        }
        for (int i = outputCount - 1; i >= firstRigOutput; i--)
            graph.DestroyOutput(graph.GetOutput(i));
        poseOutput = new FootRigPoseOutput(graph, constrainedPose, GetComponent<Animator>(),
            leftFoot.constraint.data, rightFoot.constraint.data);
        return rigBuilder;
    }

    // 在包的场景同步作业之后、各层约束之前连接左右脚各自的目标输入。
    private Playable AppendGoalInputs(PlayableGraph graph, Playable upstream, RigBuilder builder)
    {
        Animator animator = GetComponent<Animator>();
        foreach (RigLayer layer in builder.layers)
        {
            if (!layer.IsValid())
                continue;
            for (int i = 0; i < layer.constraints.Length; i++)
            {
                Component constraint = layer.constraints[i].component;
                if (constraint == leftFoot.constraint)
                    upstream = leftFoot.BindInput(graph, upstream, animator, layer, (TwoBoneIKConstraintJob)layer.jobs[i]);
                else if (constraint == rightFoot.constraint)
                    upstream = rightFoot.BindInput(graph, upstream, animator, layer, (TwoBoneIKConstraintJob)layer.jobs[i]);
            }
        }
        return upstream;
    }

    // 更新两脚目标，并报告本帧是否有任一脚需要高度修正。
    internal bool UpdateTargets()
    {
        DiscardSolvedPose();
        if (!leftFoot.goalInput.IsValid() || !rightFoot.goalInput.IsValid())
            return false;
        float planeY = transform.position.y + solePlaneOffset;
        float minNormalY = motor.MinWalkableNormalY;
        PhysicsScene physicsScene = gameObject.scene.GetPhysicsScene();
        UpdateFootTarget(ref leftFoot, physicsScene, planeY, minNormalY);
        UpdateFootTarget(ref rightFoot, physicsScene, planeY, minNormalY);
        return leftFoot.needsPose || rightFoot.needsPose;
    }

    // 从脚掌中点探测地面，把相对参考面的高差加到当前动画脚踝上。
    private void UpdateFootTarget(ref Foot foot, PhysicsScene physicsScene, float planeY, float minNormalY)
    {
        ref TwoBoneIKConstraintData leg = ref foot.constraint.data;
        Vector3 ankle = leg.tip.position;
        foot.animatedRotation = leg.tip.rotation;
        Vector3 origin = (ankle + foot.toes.position) * 0.5f;
        origin.y = planeY + probeAbove;

        float offset = ProbeHeightOffset(physicsScene, origin, planeY, minNormalY);
        if (Mathf.Abs(offset) <= HeightTolerance)
            offset = 0f;
        leg.target.position = ankle + Vector3.up * offset;
        foot.constraint.weight = offset == 0f ? 0f : 1f;
        FootGoalJob job = foot.goalInput.GetJobData<FootGoalJob>();
        job.position = leg.target.position;
        job.positionWeight = leg.targetPositionWeight;
        job.weight = foot.layer.active ? foot.layer.rig.weight * foot.constraint.weight : 0f;
        foot.needsPose = job.weight > 0f && job.positionWeight > 0f;
        foot.goalInput.SetJobData(job);
    }

    // 仅在整条 IK 链已完成求值后发布本帧可呈现的结果。
    internal void QueueSolvedPose(FootRigPoseOutput.LegPose left, FootRigPoseOutput.LegPose right)
    {
        leftFoot.solvedPose = left;
        rightFoot.solvedPose = right;
        solvedFrame = Time.frameCount;
    }

    // 在 Animator 写入结束后将已解算的腿姿应用到角色，双脚各自决定是否需要修正。
    private void LateUpdate()
    {
        if (solvedFrame != Time.frameCount)
            return;
        if (leftFoot.needsPose)
            leftFoot.solvedPose.Apply(leftFoot.constraint.data, leftFoot.animatedRotation);
        if (rightFoot.needsPose)
            rightFoot.solvedPose.Apply(rightFoot.constraint.data, rightFoot.animatedRotation);
        DiscardSolvedPose();
    }

    // 使尚未提交到场景骨架的腿姿失效。
    internal void DiscardSolvedPose()
    {
        solvedFrame = -1;
    }

    // 取最近的可行走外部表面，探空时返回零使本脚恢复动画姿势。
    private float ProbeHeightOffset(PhysicsScene physicsScene, Vector3 origin, float planeY, float minNormalY)
    {
        float distance = probeAbove + probeBelow;
        int count = physicsScene.Raycast(origin, Vector3.down, hits, distance, groundLayers, QueryTriggerInteraction.Ignore);
        // 满缓冲区的返回顺序不保证包含最近的有效地面，扩容后重查这条射线。
        while (count == hits.Length)
        {
            Array.Resize(ref hits, hits.Length * 2);
            count = physicsScene.Raycast(origin, Vector3.down, hits, distance, groundLayers, QueryTriggerInteraction.Ignore);
        }

        float nearest = float.PositiveInfinity;
        float offset = 0f;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = hits[i];
            if (hit.distance >= nearest || hit.normal.y < minNormalY || hit.collider.transform.IsChildOf(transform))
                continue;

            nearest = hit.distance;
            offset = hit.point.y - planeY;
        }
        return offset;
    }

    // 组件单独停用或移除时释放两脚权重，共享图仍由角色播放器持有。
    private void OnDisable()
    {
        DiscardSolvedPose();
        if (!Application.isPlaying)
            return;
        if (leftFoot.constraint != null)
            leftFoot.constraint.weight = 0f;
        if (rightFoot.constraint != null)
            rightFoot.constraint.weight = 0f;
    }
}
