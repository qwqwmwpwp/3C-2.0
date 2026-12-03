using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;
using UnityEngine.Playables;

// 在基础动画求值后，用两脚各自探得的地面位置和坡度驱动腿部约束。
[DisallowMultipleComponent]
[RequireComponent(typeof(Player), typeof(RigBuilder))]
public sealed class FootHeightRigDriver : MonoBehaviour
{
    private const float HeightTolerance = 0.0005f; // 世界单位为米，忽略平地探测中的浮点残差。
    private const float SlopeTolerance = 0.1f; // 单位为度，接近水平时保留原脚掌朝向。

    // 保存一只脚的约束、鞋底标定和本帧的求解结果。
    [Serializable]
    private struct Foot
    {
        public TwoBoneIKConstraint constraint;
        public Transform toes;
        public Transform sole; // 鞋底中心，局部前方指向鞋尖，局部上方垂直鞋底。
        [NonSerialized] public AnimationScriptPlayable goalInput;
        [NonSerialized] public RigLayer layer;
        [NonSerialized] public Quaternion animatedRotation, targetRotationOffset;
        [NonSerialized] public FootRigPoseOutput.LegPose solvedPose;
        [NonSerialized] public Vector2 legTurn; // 屈膝平面偏角、小腿长轴偏角。
        [NonSerialized] public bool needsPose;
        [NonSerialized] public bool tilts;
        [NonSerialized] public float configuredPosition, configuredRotation;

        // 在播放图绑定前保存本脚配置，运行帧只调整目标和本次求解的整体权重。
        public void CaptureWeights()
        {
            configuredPosition = constraint.data.targetPositionWeight;
            configuredRotation = constraint.data.targetRotationWeight;
        }

        public bool IsValid => constraint != null && constraint.IsValid() && toes != null;

        // 有效腿姿只写回一次，仅高度修正时保留同帧原动画的脚踝旋转。
        public void ApplySolvedPose()
        {
            if (needsPose)
                solvedPose.Apply(constraint.data, tilts ? solvedPose.ankleRotation : animatedRotation);
        }

        // 在约束前插入目标输入作业，并复用该腿求解器已经绑定的权重句柄。
        public Playable BindInput(PlayableGraph graph, Playable upstream, Animator animator,
            RigLayer rigLayer, TwoBoneIKConstraintJob solver)
        {
            layer = rigLayer;
            targetRotationOffset = solver.targetOffset.rotation;
            var job = new FootGoalJob
            {
                target = ReadWriteTransformHandle.Bind(animator, constraint.data.target),
                weightHandle = solver.jobWeight,
                positionWeightHandle = solver.targetPositionWeight,
                rotationWeightHandle = solver.targetRotationWeight,
                positionWeight = configuredPosition,
                rotationWeight = configuredRotation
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
        public FloatProperty rotationWeightHandle;
        public Vector3 position;
        public Quaternion rotation;
        public float weight;
        public float positionWeight;
        public float rotationWeight;

        // 写入本帧目标的世界位置、旋转及各自的求解权重。
        public void ProcessAnimation(AnimationStream stream)
        {
            target.SetGlobalTR(stream, position, rotation);
            weightHandle.Set(stream, weight);
            positionWeightHandle.Set(stream, positionWeight);
            rotationWeightHandle.Set(stream, rotationWeight);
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

    // 在腿部约束之前提交骨盆横移和各身体部位的世界姿势。
    private struct PelvisJob : IAnimationJob
    {
        public TransformStreamHandle hips, chest, head;
        public bool hasChest, hasHead, turning;
        public Quaternion hipsRotation, chestRotation, headRotation;
        public Vector3 offset;

        // 从同帧基础姿势出发，父子骨骼各自采用绝对角度以避免重复叠加。
        public void ProcessAnimation(AnimationStream stream)
        {
            hips.SetPosition(stream, hips.GetPosition(stream) + offset);
            if (!turning)
                return;
            hips.SetRotation(stream, hipsRotation);
            if (hasChest)
                chest.SetRotation(stream, chestRotation);
            if (hasHead)
                head.SetRotation(stream, headRotation);
        }

        // 刚体独立负责角色的根运动。
        public void ProcessRootMotion(AnimationStream stream) { }
    }

    private GroundGait gait;
    private FootGroundProbe probe;
    private GroundMovementMotor motor;
    private Transform hips, chest, head;
    private FootRigPoseOutput poseOutput;
    private PelvisJob bodyPose;
    private AnimationScriptPlayable pelvisNode;
    private Vector3 pelvisOffset, solvedPelvis;
    private bool applyPelvis;

    // 将组件上的既有探测配置提供给行为规划，禁用视觉 IK 后仍可使用。
    internal FootGroundProbe CreateProbe(GroundMovementMotor groundMotor)
    {
        return new FootGroundProbe(groundMotor, solePlaneOffset, probeAbove, probeBelow, groundLayers);
    }

    // 接入本角色共享的脚步，使待机和移动读取同一支撑。
    internal void SetGait(GroundGait groundGait)
    {
        gait = groundGait;
        probe = gait.Feet.Probe;
    }
    private int solvedFrame = -1, observedFrame = -1;
    private bool calibratedClips;

    // 使用同角色 Avatar 的基础动画流一次性取得有效步长和鞋底触地参考。
    internal void CalibrateClips(PlayableGraph graph, AnimationPlayableOutput output, Playable basePose,
        Animator animator, IReadOnlyDictionary<string, AnimationClip> clips)
    {
        if (calibratedClips || gait == null)
            return;
        gait.Clips.Measure(graph, output, basePose, animator, clips, this, gait.Animation);
        calibratedClips = true;
    }

    // 在未加约束的姿势上读取角色局部水平位置和鞋尖朝向。
    internal FootLanding ReadLanding(bool left)
    {
        Foot foot = left ? leftFoot : rightFoot;
        Quaternion inverse = Quaternion.Inverse(transform.rotation);
        Vector3 local = inverse * (Center(foot) - transform.position);
        Vector3 heading = inverse * Heading(foot);
        return new FootLanding(local.x, local.z, Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg);
    }

    // 将包生成的同步与约束作业串接在基础姿势之后，交给播放器的同一个输出。
    internal RigBuilder BindToGraph(PlayableGraph graph, Playable basePose, out FootRigPoseOutput poseOutput)
    {
        this.poseOutput = poseOutput = null;
        calibratedClips = false;
        Playable constrainedPose = basePose;
        RigBuilder rigBuilder = GetComponent<RigBuilder>();
        motor = GetComponent<GroundMovementMotor>();
        probe ??= CreateProbe(motor);
        rigBuilder.enabled = false;
        int firstRigOutput = graph.GetOutputCount();
        bool validFeet = leftFoot.IsValid && rightFoot.IsValid;
        if (validFeet)
        {
            leftFoot.CaptureWeights();
            rightFoot.CaptureWeights();
        }
        if (!validFeet || !rigBuilder.Build(graph))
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
        this.poseOutput = poseOutput = new FootRigPoseOutput(graph, constrainedPose, GetComponent<Animator>(),
            leftFoot.constraint.data, rightFoot.constraint.data);
        return rigBuilder;
    }

    // 在包的场景同步作业之后、各层约束之前连接左右脚各自的目标输入。
    private Playable AppendGoalInputs(PlayableGraph graph, Playable upstream, RigBuilder builder)
    {
        Animator animator = GetComponent<Animator>();
        hips = animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        if (hips != null)
        {
            chest = animator.GetBoneTransform(HumanBodyBones.Chest) ?? animator.GetBoneTransform(HumanBodyBones.Spine);
            head = animator.GetBoneTransform(HumanBodyBones.Head);
            bodyPose = new PelvisJob { hips = animator.BindStreamTransform(hips), hasChest = chest != null, hasHead = head != null };
            if (chest != null)
                bodyPose.chest = animator.BindStreamTransform(chest);
            if (head != null)
                bodyPose.head = animator.BindStreamTransform(head);
            pelvisNode = AnimationScriptPlayable.Create(graph, bodyPose);
            pelvisNode.AddInput(upstream, 0, 1f);
            upstream = pelvisNode;
        }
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

    // 根据同帧未约束动画准备骨盆和两脚目标，任一修正生效时触发第二次求值。
    internal bool UpdateTargets(float upperBodyFreedom)
    {
        DiscardSolvedPose();
        if (!leftFoot.goalInput.IsValid() || !rightFoot.goalInput.IsValid())
            return false;
        if (!motor.TryGetGround(out _, out _))
            return false;
        observedFrame = Time.frameCount;
        pelvisOffset = Vector3.zero;
        if (pelvisNode.IsValid())
        {
            float shift = gait != null ? gait.BodyShift : 0f;
            float rigWeight = Mathf.Min(ActiveWeight(leftFoot), ActiveWeight(rightFoot));
            pelvisOffset = transform.right * (shift * rigWeight);
            float lead = (gait?.TurnLead ?? 0f) * rigWeight;
            bodyPose.offset = pelvisOffset;
            bodyPose.turning = Mathf.Abs(lead) > 0.01f;
            bodyPose.hipsRotation = Quaternion.AngleAxis(lead * 0.15f, Vector3.up) * hips.rotation;
            if (chest != null)
                bodyPose.chestRotation = Quaternion.AngleAxis(lead * 0.45f * upperBodyFreedom, Vector3.up) * chest.rotation;
            if (head != null)
                bodyPose.headRotation = Quaternion.AngleAxis(lead * 0.7f * upperBodyFreedom, Vector3.up) * head.rotation;
            pelvisNode.SetJobData(bodyPose);
            applyPelvis = bodyPose.turning || pelvisOffset.sqrMagnitude > 0.00000001f;
            solvedPelvis = hips.position + pelvisOffset;
        }
        UpdateFootTarget(ref leftFoot, true);
        UpdateFootTarget(ref rightFoot, false);
        poseOutput.SetLegTurns(leftFoot.legTurn, rightFoot.legTurn);
        return applyPelvis || leftFoot.needsPose || rightFoot.needsPose;
    }

    // 读取本脚基础鞋底中心，旧预制体缺标记时使用踝与趾的中点。
    private static Vector3 Center(Foot foot) => foot.sole != null ? foot.sole.position :
        (foot.constraint.data.tip.position + foot.toes.position) * 0.5f;

    // 取得与模型骨骼轴独立的鞋尖方向。
    private Vector3 Heading(Foot foot) => foot.sole != null ? foot.sole.forward : transform.forward;

    // 读取所在 Rig 层的实际影响权重。
    private static float ActiveWeight(Foot foot) => foot.layer.active ? foot.layer.rig.weight : 0f;

    // 统一计算支撑、摆动和普通地形修正，最终只向约束写入一次绝对目标。
    private void UpdateFootTarget(ref Foot foot, bool left)
    {
        ref TwoBoneIKConstraintData leg = ref foot.constraint.data;
        Vector3 ankle = leg.tip.position;
        foot.animatedRotation = leg.tip.rotation;
        Vector3 center = Center(foot);
        Vector3 heading = Heading(foot);
        float planeY = transform.position.y + solePlaneOffset;
        var pose = new GroundFootPose { TiltWeight = 1f };
        if (gait != null && gait.Feet.Tracking)
            pose = gait.EvaluateFoot(left, center, heading, Time.deltaTime);

        // 地形高度独立于水平趋向；抬跟时用动画趾根作为旋转支点，保留原来的蹬地。
        Vector3 pivot = Vector3.Lerp(center, foot.toes.position, pose.Roll);
        Vector3 shifted = pivot + pose.Offset;
        Quaternion yaw = Quaternion.AngleAxis(pose.Yaw, Vector3.up);
        Quaternion delta = yaw;
        float height = 0f;
        bool hasSurface = probe.TryContact(shifted, yaw * heading, out FootContact contact);
        if (gait != null && gait.Feet.Tracking && (!gait.Moving || left != gait.SwingLeft) &&
            gait.Feet.LostSupport(left, contact))
        {
            // 换面这一帧释放旧接触差，地形采样仍取真实鞋底下方。
            pose.Offset = Vector3.zero;
            pose.LegYaw = 0f;
            yaw = delta = Quaternion.identity;
            shifted = pivot;
            hasSurface = probe.TryContact(shifted, yaw * heading, out contact);
        }
        if (hasSurface)
        {
            height = (contact.Point.y - planeY) * pose.TiltWeight;
            if (foot.sole != null && Vector3.Angle(Vector3.up, contact.Normal) > SlopeTolerance)
                delta = Quaternion.Slerp(Quaternion.identity, GetSlopeTilt(yaw * heading, contact.Normal), pose.TiltWeight) * yaw;
            if (foot.sole != null)
                height = Mathf.Max(height, contact.Point.y - pivot.y);
        }
        float rigWeight = ActiveWeight(foot);
        float rotationWeight = rigWeight * foot.configuredRotation;
        foot.tilts = Quaternion.Angle(Quaternion.identity, delta) * rotationWeight > SlopeTolerance;
        if (!foot.tilts)
            delta = Quaternion.identity;
        Quaternion rotation = delta * foot.animatedRotation;
        Quaternion pelvisDelta = applyPelvis && bodyPose.turning
            ? bodyPose.hipsRotation * Quaternion.Inverse(hips.rotation) : Quaternion.identity;
        // 与双骨求解器使用相同的输入姿势、保留偏移和线性四元数混合，绕同一支点补偿。
        Quaternion solvedRotation = foot.tilts
            ? Quaternion.Lerp(pelvisDelta * foot.animatedRotation, rotation * foot.targetRotationOffset, rotationWeight)
            : foot.animatedRotation;
        Quaternion applied = solvedRotation * Quaternion.Inverse(foot.animatedRotation);
        Vector3 lever = pivot - ankle;
        Vector3 position = ankle + pose.Offset + Vector3.up * height + lever - applied * lever;
        Vector3 hip = leg.root.position + pelvisOffset;
        if (applyPelvis && bodyPose.turning)
            hip = solvedPelvis + pelvisDelta * (leg.root.position - hips.position);
        // 没有修正时直接沿用原动画，包括腿自然伸直的帧。
        if ((position - ankle).sqrMagnitude > HeightTolerance * HeightTolerance || applyPelvis)
        {
            float reach = Vector3.Distance(leg.root.position, leg.mid.position) + Vector3.Distance(leg.mid.position, ankle);
            position = hip + Vector3.ClampMagnitude(position - hip, Mathf.Max(0f, reach - 0.001f));
        }

        float limit = gait?.ShinTwistLimit ?? 0f;
        float legYaw = Mathf.Clamp(pose.LegYaw, -limit, limit);
        foot.legTurn = new Vector2(legYaw * 0.55f, legYaw) * rigWeight;
        foot.needsPose = rigWeight > 0f && (foot.tilts || applyPelvis || foot.legTurn.sqrMagnitude > 0.0001f ||
            ((position - ankle).sqrMagnitude > HeightTolerance * HeightTolerance && foot.configuredPosition > 0f));
        foot.constraint.weight = foot.needsPose ? 1f : 0f;
        var job = foot.goalInput.GetJobData<FootGoalJob>();
        job.position = position;
        job.rotation = rotation;
        job.weight = foot.needsPose ? rigWeight : 0f;
        leg.target.SetPositionAndRotation(position, rotation);
        foot.goalInput.SetJobData(job);
    }

    // 沿鞋尖水平方向增加纵坡倾角，再绕新的鞋尖方向增加横坡倾角，保留动画滚脚。
    private Quaternion GetSlopeTilt(Vector3 shoeForward, Vector3 normal)
    {
        Vector3 heading = Vector3.ProjectOnPlane(shoeForward, Vector3.up);
        if (heading.sqrMagnitude < 0.000001f)
            heading = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        if (heading.sqrMagnitude < 0.000001f)
            heading = Vector3.forward;
        heading.Normalize();
        Vector3 tangent = (heading - Vector3.up * (Vector3.Dot(normal, heading) / normal.y)).normalized;
        Quaternion pitch = Quaternion.FromToRotation(heading, tangent);
        float roll = Vector3.SignedAngle(pitch * Vector3.up, normal, tangent);
        return Quaternion.AngleAxis(roll, pitch * shoeForward) * pitch;
    }

    // 仅在整条 IK 链已完成求值后发布本帧可呈现的结果。
    internal void QueueSolvedPose(FootRigPoseOutput.LegPose left, FootRigPoseOutput.LegPose right)
    {
        leftFoot.solvedPose = left;
        rightFoot.solvedPose = right;
        solvedFrame = Time.frameCount;
    }

    // 最终腿姿写回后记录真正呈现的鞋底；平地无需二次求解时也可采集。
    private void LateUpdate()
    {
        if (solvedFrame == Time.frameCount)
        {
            if (applyPelvis && hips != null)
            {
                hips.position = solvedPelvis;
                if (bodyPose.turning)
                {
                    hips.rotation = bodyPose.hipsRotation;
                    if (chest != null)
                        chest.rotation = bodyPose.chestRotation;
                    if (head != null)
                        head.rotation = bodyPose.headRotation;
                }
            }
            leftFoot.ApplySolvedPose();
            rightFoot.ApplySolvedPose();
        }
        if (observedFrame == Time.frameCount && gait != null)
        {
            gait.Feet.RecordPresented(true, Center(leftFoot), Heading(leftFoot));
            gait.Feet.RecordPresented(false, Center(rightFoot), Heading(rightFoot));
        }
        DiscardSolvedPose();
    }

    // 使尚未提交到场景骨架的腿姿失效。
    internal void DiscardSolvedPose()
    {
        solvedFrame = observedFrame = -1;
        applyPelvis = false;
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
