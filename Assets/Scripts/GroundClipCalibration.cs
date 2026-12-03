using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

// 记录基础动画在角色根坐标系下的鞋底水平位置（世界米）和鞋尖偏航角。
internal struct FootLanding
{
    internal Vector3 Offset, MidSupport;
    internal float Yaw;

    // 建立一个角色局部的触地样本。
    internal FootLanding(float side, float forward, float yaw)
    {
        Offset = MidSupport = new Vector3(side, 0f, forward);
        Yaw = yaw;
    }
}

// 从同一角色的未加约束姿势标定左右脚落地和有效步长，缺少素材时保留源片段初值。
internal sealed class GroundClipCalibration
{
    // 保存一种动作两脚的触地样本和左右脚平均单步距离。
    private sealed class ClipFeet
    {
        internal FootLanding Left, Right;
        internal float Stride;

        // 采用原 FBX 鞋底与髋部的水平偏移作为尚未求值时的初值。
        internal ClipFeet(FootLanding left, FootLanding right, float stride = 0f)
        {
            Left = left;
            Right = right;
            Stride = stride;
        }

        // 读取对应侧的触地样本。
        internal FootLanding For(bool left) => left ? Left : Right;
    }

    private readonly ClipFeet walk, run;
    private readonly ClipFeet idle = new ClipFeet(new FootLanding(-0.05f, 0.30f, 45f), new FootLanding(0.085f, -0.26f, 72f));
    private readonly ClipFeet stop = new ClipFeet(new FootLanding(0f, 0.54f, 45f), new FootLanding(0.10f, -0.30f, 72f));
    internal float WalkStride => walk.Stride;
    internal float RunStride => run.Stride;

    // 读取角色的后备步长；首次有基础姿势输出时再取得实际 Avatar 的标定。
    internal GroundClipCalibration(GroundMoveSettings settings)
    {
        walk = new ClipFeet(new FootLanding(-0.025f, 0.36f, -2f), new FootLanding(0.034f, 0.36f, -3f),
            Mathf.Max(0.01f, settings.WalkStepLength));
        walk.Left.MidSupport.z = walk.Right.MidSupport.z = 0.035f;
        run = new ClipFeet(new FootLanding(-0.126f, 0.22f, -17f), new FootLanding(0.12f, 0.26f, 8f),
            Mathf.Max(0.01f, settings.RunStepLength));
        run.Left.MidSupport.z = run.Right.MidSupport.z = -0.08f;
    }

    // 按实际混合权重和走跑动作幅度预测触地姿势，淡入的待机贡献也保留在内。
    internal FootLanding Landing(bool left, Vector3 weights, float amplitude)
    {
        FootLanding rest = idle.For(left);
        FootLanding result = rest;
        Add(ref result, rest, walk.For(left), weights.x * amplitude);
        Add(ref result, rest, run.For(left), weights.y * amplitude);
        Add(ref result, rest, stop.For(left), weights.z);
        return result;
    }

    // 从同一个待机参考累加各片段贡献，跨越正负 180 度时沿较短方向混合。
    private static void Add(ref FootLanding result, FootLanding rest, FootLanding clip, float weight)
    {
        result.Offset += (clip.Offset - rest.Offset) * weight;
        result.MidSupport += (clip.MidSupport - rest.MidSupport) * weight;
        result.Yaw += Mathf.DeltaAngle(rest.Yaw, clip.Yaw) * weight;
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
            MeasureClip("Idle", idle, false);
            MeasureClip("Walk", walk, false);
            MeasureClip("Run", run, true);
            MeasureClip("Run To Stop", stop, false);
        }
        finally
        {
            output.SetSourcePlayable(basePose);
            animator.fireEvents = fireEvents;
        }

        // 用现有片段一次采集两侧触地，随后断开临时节点、还原实际输出。
        void MeasureClip(string name, ClipFeet data, bool running)
        {
            if (!clips.TryGetValue(name, out AnimationClip clip) || !clip || clip.length <= 0f)
                return;
            var node = AnimationClipPlayable.Create(graph, clip);
            try
            {
                node.Play();
                node.SetSpeed(0d);
                output.SetSourcePlayable(node);
                if (data == walk || data == run)
                {
                    var cycle = running ? settings.Run : settings.Walk;
                    float l = SampleStride(true, cycle, settings.Support(true, running), out FootLanding left);
                    float r = SampleStride(false, cycle, settings.Support(false, running), out FootLanding right);
                    if (l > 0.01f && r > 0.01f && Mathf.Max(l, r) < 2f * Mathf.Min(l, r))
                    {
                        data.Left = left;
                        data.Right = right;
                        data.Stride = 0.5f * (l + r);
                    }
                }
                else
                {
                    Sample(0d);
                    data.Left = feet.ReadLanding(true);
                    if (data == stop)
                        Sample(14d / 21d);
                    data.Right = feet.ReadLanding(false);
                }
            }
            finally
            {
                output.SetSourcePlayable(basePose);
                graph.DestroyPlayable(node);
            }

            // 用踩实到抬跟期间的鞋底后移距离除以该段步相，得到与角色相符的单步长度。
            float SampleStride(bool left, LocomotionAnimationSettings.ClipCycle cycle,
                LocomotionAnimationSettings.SupportTiming contact, out FootLanding landing)
            {
                int step = left ? 0 : 1;
                Sample(CycleTime(cycle, step));
                landing = feet.ReadLanding(left);
                Sample(CycleTime(cycle, step + contact.Flat));
                float planted = feet.ReadLanding(left).Offset.z;
                Sample(CycleTime(cycle, step + (contact.Flat + contact.Heel) * 0.5f));
                landing.MidSupport = feet.ReadLanding(left).Offset;
                Sample(CycleTime(cycle, step + contact.Heel));
                return (planted - feet.ReadLanding(left).Offset.z) / Mathf.Max(0.01f, contact.Heel - contact.Flat);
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
