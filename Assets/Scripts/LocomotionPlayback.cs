using System;
using UnityEngine;

// 为当前移动周期请求走跑片段，按物理落脚时机分别调整仍在混合的播放实例。
internal sealed class LocomotionPlayback
{
    // 跟踪一种步态的播放实例及其与物理落脚序号的对应关系。
    private sealed class Track
    {
        private readonly string name;
        private AnimationSystem.Playback playback;
        private double cycleOffset;

        // 指定该步态在通用播放表中的名字。
        internal Track(string name)
        {
            this.name = name;
        }

        // 首次进入时从对应脚位起播，反向混合时沿用已有实例及其累计时间。
        internal bool Select(AnimationSystem animation, LocomotionAnimationSettings.ClipCycle timing,
            double step, bool newGroundCycle)
        {
            double expected = timing.PositionAtStep(step);
            float phase = (float)(expected - Math.Floor(expected));
            var options = new AnimationSystem.PlayOptions(phase, rangeEnd: timing.CycleEnd, restart: newGroundCycle);
            if (!animation.TryPlay(name, options, out AnimationSystem.Playback instance))
                return false;

            if (instance != playback && instance.TryGetTime(out AnimationSystem.PlaybackTime time))
                cycleOffset = Math.Round(expected - (time.CompletedLoops + time.Phase));
            playback = instance;
            return true;
        }

        // 依据同一次落脚的剩余片段时间和物理时间调速，近落脚时使用当前步频。
        internal void SetCadence(LocomotionAnimationSettings.ClipCycle timing, double step,
            float stepsPerSecond, float deltaTime)
        {
            if (playback == null)
                return;
            if (!playback.TryGetTime(out AnimationSystem.PlaybackTime time))
            {
                playback = null;
                return;
            }
            if (stepsPerSecond <= 0f)
            {
                playback.TrySetSpeed(0f);
                return;
            }

            double stepStart = Math.Floor(step);
            double nextFoot = timing.PositionAtStep(stepStart + 1d);
            double span = nextFoot - timing.PositionAtStep(stepStart);
            double baseRate = span * time.DurationSeconds * stepsPerSecond;
            double remainingSeconds = (stepStart + 1d - step) / stepsPerSecond;
            double rate = baseRate;
            if (remainingSeconds > Math.Max(deltaTime, 0.03d))
            {
                // 使用累计循环序号，已经稍早触地的片段只需减速，不会追赶下一圈的同名落脚。
                double played = time.CompletedLoops + time.Phase + cycleOffset;
                double secondsToContact = (nextFoot - played) * time.DurationSeconds;
                rate = Math.Max(0d, Math.Min(2d * baseRate, secondsToContact / remainingSeconds));
            }
            playback.TrySetSpeed((float)rate);
        }

        // 释放移动侧的调速权，失去支撑时另外定住正在显示的地面姿势。
        internal void Release(bool holdPose)
        {
            if (holdPose)
                playback?.TrySetSpeed(0f);
            playback = null;
        }
    }

    private readonly AnimationSystem animation;
    private readonly LocomotionAnimationSettings settings;
    private readonly Track walk = new Track("Walk");
    private readonly Track run = new Track("Run");
    private Track selected;

    // 将移动表现绑定到本角色的通用播放入口和素材标定。
    internal LocomotionPlayback(AnimationSystem animation, LocomotionAnimationSettings settings)
    {
        this.animation = animation ?? throw new ArgumentNullException(nameof(animation));
        this.settings = settings ?? new LocomotionAnimationSettings();
    }

    // 达到起步实速时接管播放，之后按物理步频更新淡入与淡出两段直到交接。
    internal void Update(bool running, bool canStart, double startStep, float stepsPerSecond, float deltaTime)
    {
        if (selected == null && !canStart)
            return;

        Track next = running ? run : walk;
        if (selected != next && next.Select(animation, running ? settings.Run : settings.Walk, startStep, selected == null))
            selected = next;
        walk.SetCadence(settings.Walk, startStep, stepsPerSecond, deltaTime);
        run.SetCadence(settings.Run, startStep, stepsPerSecond, deltaTime);
    }

    // 结束本轮走跑的时间反馈，使退出后的移动行为不再操作旧片段。
    internal void Reset(bool holdPose = false)
    {
        walk.Release(holdPose);
        run.Release(holdPose);
        selected = null;
    }
}
