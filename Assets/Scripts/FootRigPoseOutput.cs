using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;
using UnityEngine.Playables;

// 在双骨 IK 作业之后读取最终腿姿，交给场景骨架逐帧呈现。
internal sealed class FootRigPoseOutput : IDisposable
{
    // 保存最终世界旋转，保留绕腿骨自身长轴的扭转。
    internal struct LegPose
    {
        public Quaternion thigh, shin, ankleRotation;

        // 从父到子写回完整旋转，脚踝继续采用本脚选定的接触姿态。
        public void Apply(TwoBoneIKConstraintData leg, Quaternion footRotation)
        {
            leg.root.rotation = thigh;
            leg.mid.rotation = shin;
            leg.tip.rotation = footRotation;
        }
    }

    // 将约束使用的三个关节绑定到同一动画流。
    private struct Chain
    {
        private TransformStreamHandle root, mid, tip;

        // 绑定大腿、小腿和脚踝的流内变换。
        public Chain(Animator animator, TwoBoneIKConstraintData leg)
        {
            root = animator.BindStreamTransform(leg.root);
            mid = animator.BindStreamTransform(leg.mid);
            tip = animator.BindStreamTransform(leg.tip);
        }

        // 围绕髋踝连线旋转原有屈膝平面，再绕小腿长轴施加有限扭转，保持踝点和脚掌方向。
        public LegPose Read(AnimationStream stream, Vector2 legTurn)
        {
            Quaternion foot = tip.GetRotation(stream);
            if (legTurn.sqrMagnitude > 0.0001f)
            {
                Vector3 ankle = tip.GetPosition(stream);
                Vector3 hipAxis = root.GetPosition(stream) - ankle;
                if (hipAxis.sqrMagnitude > 0.000001f)
                    root.SetRotation(stream, Quaternion.AngleAxis(legTurn.x, hipAxis) * root.GetRotation(stream));
                Vector3 shinAxis = mid.GetPosition(stream) - tip.GetPosition(stream);
                if (shinAxis.sqrMagnitude > 0.000001f)
                    mid.SetRotation(stream, Quaternion.AngleAxis(legTurn.y, shinAxis) * mid.GetRotation(stream));
                tip.SetRotation(stream, foot);
            }
            return new LegPose
            {
                thigh = root.GetRotation(stream),
                shin = mid.GetRotation(stream),
                ankleRotation = foot
            };
        }
    }

    // 在共享图的末端采集两脚的解算结果。
    private struct CaptureJob : IAnimationJob
    {
        public Chain left, right;
        public Vector2 leftTurn, rightTurn;
        public NativeArray<LegPose> result;

        // 将本次图求值的两条腿姿写入主线程与作业共用的缓冲区。
        public void ProcessAnimation(AnimationStream stream)
        {
            result[0] = left.Read(stream, leftTurn);
            result[1] = right.Read(stream, rightTurn);
        }

        // 保留基础动画的根运动。
        public void ProcessRootMotion(AnimationStream stream) { }
    }

    private NativeArray<LegPose> result;
    private readonly AnimationScriptPlayable capture;
    public Playable Node => capture;
    public LegPose Left => result[0];
    public LegPose Right => result[1];

    // 在原有约束链之后接入采集节点，缓冲区与播放图共用生命周期。
    public FootRigPoseOutput(PlayableGraph graph, Playable solvedPose, Animator animator,
        TwoBoneIKConstraintData left, TwoBoneIKConstraintData right)
    {
        result = new NativeArray<LegPose>(2, Allocator.Persistent);
        var job = new CaptureJob { left = new Chain(animator, left), right = new Chain(animator, right), result = result };
        capture = AnimationScriptPlayable.Create(graph, job);
        capture.AddInput(solvedPose, 0, 1f);
    }

    // 在同一播放时间求值前提交左右腿各自的屈膝平面偏角与小腿长轴偏角。
    internal void SetLegTurns(Vector2 left, Vector2 right)
    {
        var job = capture.GetJobData<CaptureJob>();
        job.leftTurn = left;
        job.rightTurn = right;
        capture.SetJobData(job);
    }

    // 在播放图停止访问作业后释放姿势缓冲区。
    public void Dispose()
    {
        if (result.IsCreated)
            result.Dispose();
    }
}
