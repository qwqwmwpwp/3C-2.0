using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

// 从未加约束的走跑片段测量左右脚的平均单步长度。
internal sealed class GroundClipCalibration
{
    internal float WalkStride { get; private set; }
    internal float RunStride { get; private set; }

    // 采用角色的后备步长，直到对应片段成功标定。
    internal GroundClipCalibration(GroundMoveSettings settings)
    {
        WalkStride = Mathf.Max(0.01f, settings.WalkStepLength);
        RunStride = Mathf.Max(0.01f, settings.RunStepLength);
    }

    // 首次正常采样前在角色自己的动画流内测量，不推进时间，也不发送动画事件。
    internal void Measure(PlayableGraph graph, AnimationPlayableOutput output, Playable basePose, Animator animator,
        IReadOnlyDictionary<string, AnimationClip> clips, FootHeightRigDriver feet, LocomotionAnimationSettings settings)
    {
        if (animator.applyRootMotion)
            return;
        bool fireEvents = animator.fireEvents;
        animator.fireEvents = false;
        try
        {
            WalkStride = MeasureClip("Walk", false, WalkStride);
            RunStride = MeasureClip("Run", true, RunStride);
        }
        finally
        {
            output.SetSourcePlayable(basePose);
            animator.fireEvents = fireEvents;
        }

        // 采样双脚承重时的后移量，素材或测量无效时沿用原步长。
        float MeasureClip(string name, bool running, float fallback)
        {
            if (!clips.TryGetValue(name, out AnimationClip clip) || !clip || clip.length <= 0f)
                return fallback;
            var node = AnimationClipPlayable.Create(graph, clip);
            try
            {
                node.Play();
                node.SetSpeed(0d);
                output.SetSourcePlayable(node);
                var cycle = running ? settings.Run : settings.Walk;
                float left = SampleStride(true, cycle, settings.Support(true, running));
                float right = SampleStride(false, cycle, settings.Support(false, running));
                return left > 0.01f && right > 0.01f && Mathf.Max(left, right) < 2f * Mathf.Min(left, right)
                    ? 0.5f * (left + right) : fallback;
            }
            finally
            {
                output.SetSourcePlayable(basePose);
                graph.DestroyPlayable(node);
            }

            // 用踩实到抬跟期间的鞋底后移距离除以该段步相，得到与角色相符的单步长度。
            float SampleStride(bool left, LocomotionAnimationSettings.ClipCycle cycle,
                LocomotionAnimationSettings.SupportTiming contact)
            {
                int step = left ? 0 : 1;
                Sample(CycleTime(cycle, step + contact.Flat));
                float planted = feet.ReadSoleForward(left);
                Sample(CycleTime(cycle, step + contact.Heel));
                return (planted - feet.ReadSoleForward(left)) / Mathf.Max(0.01f, contact.Heel - contact.Flat);
            }

            // 直接定位到导入片段中的归一化时刻，求值不产生跨帧位移。
            void Sample(double fraction)
            {
                node.SetTime(clip.length * fraction);
                graph.Evaluate(0f);
            }
        }
    }

    // 将素材的有效循环坐标还原为完整导入片段中的采样点。
    private static double CycleTime(LocomotionAnimationSettings.ClipCycle cycle, double step)
    {
        double time = cycle.PositionAtStep(step);
        return (time - System.Math.Floor(time)) * cycle.CycleEnd;
    }
}
