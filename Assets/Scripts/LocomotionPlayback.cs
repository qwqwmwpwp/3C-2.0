using System;

// 将同一单步相位映射给所有仍参与混合的片段，包括实速为零后的最后落脚。
internal sealed class LocomotionPlayback : AnimationPresentation
{
    private readonly GroundGait gait;
    private readonly LocomotionAnimationSettings settings;
    private AnimationSystem.Playback walk, run, stop;
    private string selected;
    private float stopPhase;

    // 绑定控制实际移动的步态及本角色片段的触地标定。
    internal LocomotionPlayback(MoveBehavior movement, LocomotionAnimationSettings settings)
    {
        gait = movement.Gait;
        this.settings = settings ?? new LocomotionAnimationSettings();
    }

    // 从当前承重脚相位起播或衔接，走跑交叉淡入的两个实例保持同相位。
    internal override void Update(AnimationPlaybackLayer layer, float deltaTime)
    {
        if (!gait.Feet.Ready && !gait.Moving)
            return;
        double walkTime = settings.Walk.PositionAtStep(gait.Position);
        double runTime = settings.Run.PositionAtStep(gait.Position);
        string next = gait.StopClip ? "Run To Stop" : gait.Running ? "Run" : "Walk";
        if (next != selected)
        {
            if (next == "Run To Stop")
            {
                if (layer.TryPlayImmediate(next, new AnimationSystem.PlayOptions(gait.StopClipPosition, restart: true), out stop))
                    selected = next;
                else
                    next = "Walk";
            }
            if (next == "Walk" && SelectCycle(layer, next, walkTime, settings.Walk, out walk))
                selected = next;
            if (next == "Run" && SelectCycle(layer, next, runTime, settings.Run, out run))
                selected = next;
        }
        walk?.SamplePosition(walkTime);
        run?.SamplePosition(runTime);
        if (gait.StopClip)
            stopPhase = gait.StopClipPosition;
        stop?.SamplePosition(stopPhase);
    }

    // 姿势缩幅与标定参考使用同一组当帧混合权重。
    internal override void AfterBlend(AnimationPlaybackLayer layer)
    {
        float amplitude = layer.SetStrideAmplitude(walk, run, gait.StrideAmplitude);
        gait.SetClipWeights(layer.WeightOf(walk), layer.WeightOf(run), layer.WeightOf(stop), amplitude);
    }

    // 从有效循环内的同名落脚起始，允许反向过渡时复用淡出的实例。
    private static bool SelectCycle(AnimationPlaybackLayer layer, string name, double time,
        LocomotionAnimationSettings.ClipCycle cycle, out AnimationSystem.Playback playback)
    {
        var options = new AnimationSystem.PlayOptions((float)(time - Math.Floor(time)), rangeEnd: cycle.CycleEnd);
        return layer.TryPlayImmediate(name, options, out playback);
    }

    // 松开播放句柄，让基础层从已站稳的姿势淡入待机。
    internal override void Exit()
    {
        walk?.ReleaseSample();
        run?.ReleaseSample();
        stop?.ReleaseSample();
        selected = null;
        walk = run = stop = null;
    }
}
