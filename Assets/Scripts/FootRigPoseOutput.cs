using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;
using UnityEngine.Playables;

// 在双骨 IK 作业之后读取最终腿姿，交给场景骨架逐帧呈现。
internal sealed class FootRigPoseOutput : IDisposable
{
    // 以世界空间的两段骨骼方向记录腿的弯曲姿势，保留场景骨架自身的骨长。
    internal struct LegPose
    {
        public Vector3 thigh;
        public Vector3 shin;

        // 从大腿向脚踝对齐两段骨骼，并恢复本帧原动画的脚掌朝向。
        public void Apply(TwoBoneIKConstraintData leg, Quaternion animatedFootRotation)
        {
            if (thigh.sqrMagnitude == 0f || shin.sqrMagnitude == 0f)
                return;

            leg.root.rotation = Quaternion.FromToRotation(leg.mid.position - leg.root.position, thigh) * leg.root.rotation;
            leg.mid.rotation = Quaternion.FromToRotation(leg.tip.position - leg.mid.position, shin) * leg.mid.rotation;
            leg.tip.rotation = animatedFootRotation;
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

        // 从已完成约束的三个关节位置取得实际可达的腿姿。
        public LegPose Read(AnimationStream stream)
        {
            Vector3 knee = mid.GetPosition(stream);
            return new LegPose { thigh = knee - root.GetPosition(stream), shin = tip.GetPosition(stream) - knee };
        }
    }

    // 在共享图的末端采集两脚的解算结果。
    private struct CaptureJob : IAnimationJob
    {
        public Chain left, right;
        public NativeArray<LegPose> result;

        // 将本次图求值的两条腿姿写入主线程与作业共用的缓冲区。
        public void ProcessAnimation(AnimationStream stream)
        {
            result[0] = left.Read(stream);
            result[1] = right.Read(stream);
        }

        // 保留基础动画的根运动。
        public void ProcessRootMotion(AnimationStream stream) { }
    }

    private NativeArray<LegPose> result;
    public Playable Node { get; }
    public LegPose Left => result[0];
    public LegPose Right => result[1];

    // 在原有约束链之后接入采集节点，缓冲区与播放图共用生命周期。
    public FootRigPoseOutput(PlayableGraph graph, Playable solvedPose, Animator animator,
        TwoBoneIKConstraintData left, TwoBoneIKConstraintData right)
    {
        result = new NativeArray<LegPose>(2, Allocator.Persistent);
        var job = new CaptureJob { left = new Chain(animator, left), right = new Chain(animator, right), result = result };
        var capture = AnimationScriptPlayable.Create(graph, job);
        capture.AddInput(solvedPose, 0, 1f);
        Node = capture;
    }

    // 在播放图停止访问作业后释放姿势缓冲区。
    public void Dispose()
    {
        if (result.IsCreated)
            result.Dispose();
    }
}
