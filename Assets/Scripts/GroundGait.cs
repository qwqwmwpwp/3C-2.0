using UnityEngine;

// 持有地面单步的时钟、支撑关系及最终站姿，在行为交接时保留有效接触。
internal sealed class GroundGait
{
    private readonly GroundMoveSettings settings;
    internal LocomotionAnimationSettings Animation { get; }
    internal GroundClipCalibration Clips { get; }
    private readonly GroundMovementMotor motor;
    internal GroundFootsteps Feet { get; }
    internal bool Moving { get; private set; }
    internal bool Running { get; private set; }
    internal bool SwingLeft => (steps & 1L) != 0;
    internal bool StopClip { get; private set; }
    internal float Phase { get; private set; }
    internal double Position => steps + (double)Phase;
    internal float StopClipPosition { get; private set; }
    internal float BodyShift { get; private set; } // 沿角色右轴的视觉偏移，米。
    internal float TurnLead { get; private set; } // 转身起力与卸力产生的躯干附加偏航，度。
    internal float ShinTwistLimit => Mathf.Clamp(settings.ShinTwist, 0f, 35f);
    internal float PhaseRate => stepRate;
    private long steps;
    private bool timed;
    private float stepRate, targetAmplitude;
    private float fastTurnRate, slowTurnRate; // 同一实际转速在躯干和全身的两种响应速度，度/秒。
    private float sampledAmplitude = 1f;
    private int blendFrame = -2;
    private Vector3 clipWeights; // 实际走、跑、跑停权重，余量来自待机。
    internal float StrideAmplitude { get; private set; } = 1f;

    // 取得下一只脚在当前动作混合中的自然触地位置。
    internal FootLanding NextLanding
    {
        get
        {
            if (blendFrame >= Time.frameCount - 1)
                return Clips.Landing(SwingLeft, clipWeights, sampledAmplitude);
            var weights = new Vector3(!Running && !StopClip ? 1f : 0f, Running && !StopClip ? 1f : 0f, StopClip ? 1f : 0f);
            return Clips.Landing(SwingLeft, weights, StrideAmplitude);
        }
    }

    // 预测触地后到承重中段的行程，用于判断自然落点是否已经顺着行进方向。
    internal float SupportSeconds
    {
        get
        {
            var timing = Animation.Support(SwingLeft, Running);
            return Mathf.Min(2f, (timing.Flat + timing.Heel) * 0.5f / Mathf.Max(0.1f, stepRate));
        }
    }
    internal float RemainingSeconds => stepRate > 0f ? (1f - Phase) / stepRate : Mathf.Max(0.05f, settings.ShortStepSeconds);

    // 绑定地面观测、脚位规划和左右脚片段标定。
    internal GroundGait(GroundMoveSettings settings, LocomotionAnimationSettings animation,
        GroundMovementMotor motor, FootGroundProbe probe)
    {
        this.settings = settings;
        Animation = animation ?? new LocomotionAnimationSettings();
        Clips = new GroundClipCalibration(settings);
        this.motor = motor;
        Feet = new GroundFootsteps(motor, settings, probe);
    }

    // 待机时保持收步接触，首次着地建脚位，失去支撑立即解除锁定。
    internal void UpdateStanding()
    {
        if (!motor.TryGetGround(out _, out _))
        {
            Clear();
            return;
        }
        Feet.Stand();
        Relax(Time.deltaTime);
    }

    // 从当前站姿选脚并启动一段即使松键也能完成的起步。
    internal void Start(Vector3 direction)
    {
        Feet.Stand();
        steps = Feet.ChooseLeft(direction) ? 1 : 0;
        StrideAmplitude = Mathf.Clamp(settings.TapDistance / Clips.WalkStride, 0.12f, 1f);
        BeginStep(true, motor.CurrentOrPendingRotation);
    }

    // 上一步已经落地，从对侧脚开始下一步。
    internal void Continue(bool shortStep, Quaternion facing)
    {
        steps++;
        BeginStep(shortStep, facing);
    }

    // 从已落地的姿势迈出需要归位的一侧，步数奇偶始终匹配真实左右脚。
    internal void Gather(bool left, Quaternion facing)
    {
        steps += SwingLeft == left ? 2 : 1;
        BeginStep(true, facing);
    }

    // 重置本步时钟，同时保留左右脚在支撑面上的位置。
    private void BeginStep(bool shortStep, Quaternion facing)
    {
        Moving = true;
        timed = shortStep;
        Phase = 0f;
        StopClip = false;
        StopClipPosition = 0f;
        Feet.Begin(SwingLeft, facing);
    }

    // 用实速选择走跑，低速急转与制动使用有界的剩余摆动时长。
    internal void SetCadence(float speed, bool braking, bool turningInPlace, float brakeDistance,
        bool canUseStopClip)
    {
        float runExit = Mathf.Min(settings.RunExitSpeed, settings.RunEnterSpeed);
        if (Phase < GroundFootsteps.FreezePhase)
            Running = Running ? speed >= runExit : speed > settings.RunEnterSpeed;
        float locomotionWeight = clipWeights.x + clipWeights.y;
        bool sampled = blendFrame >= Time.frameCount - 1 && locomotionWeight > 0.01f;
        float runShare = sampled ? clipWeights.y / locomotionWeight : (Running ? 1f : 0f);
        float stride = Mathf.Lerp(Clips.WalkStride, Clips.RunStride, runShare);
        float shortRate = 1f / Mathf.Max(0.05f, settings.ShortStepSeconds);
        bool finiteStep = timed || braking || turningInPlace;
        float minDistance = Mathf.Min(settings.StartStepLength, settings.TapDistance);
        targetAmplitude = finiteStep ? Mathf.Clamp(Mathf.Max(minDistance, speed / shortRate) / stride, 0.12f, 1f) : 1f;
        // 短步通过混合待机姿势同时缩小真实步幅；普通直走完全恢复后只按素材步长推进。
        if (Phase >= GroundFootsteps.FreezePhase)
            targetAmplitude = StrideAmplitude;
        float effectiveStride = stride * Mathf.Max(0.12f, sampled ? sampledAmplitude : StrideAmplitude);
        float ordinaryRate = Mathf.Min(speed / effectiveStride, Mathf.Max(shortRate, speed / stride));
        stepRate = finiteStep ? Mathf.Max(ordinaryRate, shortRate) : ordinaryRate;
        // 收步早段重新输入时立即释放跑停片段，末段则保持已承诺的落点。
        if (!braking && Phase < GroundFootsteps.FreezePhase)
            StopClip = false;
        if (canUseStopClip && braking && !SwingLeft && Phase < 0.18f && brakeDistance >= 0.10f && brakeDistance <= 0.48f
            && Feet.FacesStopDirection(motor.CurrentOrPendingRotation))
            StopClip = true;
        if (StopClip)
        {
            stepRate = 30f / 14f; // 源片段从第 6 帧开始，到第 20 帧右脚踩实。
            targetAmplitude = 1f;
        }
    }

    // 精确消费到本步边界，余下的帧时间可供下一步继续推进。
    internal bool Advance(ref float frameTime)
    {
        float elapsed = stepRate > 0f ? Mathf.Min(frameTime, RemainingSeconds) : frameTime;
        Phase = Mathf.Clamp01(Phase + elapsed * stepRate);
        frameTime = Mathf.Max(0f, frameTime - elapsed);
        float weight = Mathf.Sin(Mathf.PI * Phase);
        StrideAmplitude = Mathf.MoveTowards(StrideAmplitude, targetAmplitude, elapsed * 4f);
        float shift = (SwingLeft ? 1f : -1f) * weight * (1f - StrideAmplitude) * 0.014f;
        BodyShift = Mathf.MoveTowards(BodyShift, shift, elapsed * 0.18f);
        if (StopClip)
            StopClipPosition = Phase * (14f / 21f);
        if (Phase < 0.99999f)
            return false;
        Phase = 1f;
        Moving = false;
        Feet.Land(SupportTiming(!SwingLeft).Heel < 1f);
        return true;
    }

    // 用实际转速的快慢响应之差表现起转牵引，转速稳定后消退，减速时自然回摆。
    internal void FollowTurn(float turnedDegrees, float dt)
    {
        if (dt <= 0f)
            return;
        float rate = turnedDegrees / dt;
        fastTurnRate = Mathf.Lerp(fastTurnRate, rate, 1f - Mathf.Exp(-dt / 0.045f));
        slowTurnRate = Mathf.Lerp(slowTurnRate, rate, 1f - Mathf.Exp(-dt / 0.16f));
        TurnLead = Mathf.Clamp((fastTurnRate - slowTurnRate) * 0.14f, -35f, 35f);
    }

    // 收步时接住身体余转并恢复均衡承重，跑停片段继续采样双脚已踩稳的尾段。
    internal void Relax(float dt, float turnedDegrees = 0f)
    {
        BodyShift = Mathf.MoveTowards(BodyShift, 0f, dt * 0.18f);
        Feet.Relax(dt);
        FollowTurn(turnedDegrees, dt);
        if (StopClip)
            StopClipPosition = Mathf.MoveTowards(StopClipPosition, 1f, dt * (30f / 21f));
    }

    // 发布本帧走跑与跑停各自对脚姿的贡献，待机过渡的余量自动保留。
    internal void SetClipWeights(float walk, float run, float stop, float amplitude)
    {
        clipWeights = new Vector3(walk, run, stop);
        sampledAmplitude = amplitude;
        blendFrame = Time.frameCount;
    }

    // 从当帧素材混合取得踩实、抬跟和离地时刻，换重与脚姿共用同一套时序。
    private LocomotionAnimationSettings.SupportTiming SupportTiming(bool left)
    {
        var walk = Animation.Support(left, false);
        var run = Animation.Support(left, true);
        walk.Flat = Mathf.Lerp(walk.Flat, run.Flat, clipWeights.y);
        walk.Heel = Mathf.Lerp(walk.Heel, run.Heel, clipWeights.y);
        walk.Off = Mathf.Lerp(walk.Off, run.Off, clipWeights.y);
        if (left)
        {
            // 跑停素材的左脚一直踩实，按片段当帧的真实贡献过渡。
            walk.Heel = Mathf.Lerp(walk.Heel, 2f, clipWeights.z);
            walk.Off = Mathf.Lerp(walk.Off, 2f, clipWeights.z);
        }
        return walk;
    }

    // 从未修正的鞋底计算水平增量，视觉权重独立于运动控制与触地时钟。
    internal GroundFootPose EvaluateFoot(bool left, Vector3 center, Vector3 heading, float dt)
    {
        return Feet.Evaluate(left, center, heading, Moving, Phase, SupportTiming(left),
            Clips.Landing(left, clipWeights, sampledAmplitude), clipWeights.y, dt);
    }

    // 中断或离地后清除步态和接触，禁止后续行为沿用过期脚位。
    internal void Clear()
    {
        Moving = Running = StopClip = false;
        fastTurnRate = slowTurnRate = TurnLead = BodyShift = Phase = 0f;
        StrideAmplitude = 1f;
        blendFrame = -2;
        clipWeights = Vector3.zero;
        Feet.Clear();
    }

    // 从新支撑脚初触到踩实之间恢复可用推力，实控与预测各自传入支撑侧。
    internal float LoadWeight(bool swingLeft, float phase)
    {
        float flat = Animation.Support(!swingLeft, Running).Flat;
        return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, Mathf.Max(0.01f, flat), phase));
    }

    // 急转新增的推力随新脚踩实而上升，旧脚抬跟后逐渐释放。
    internal float TurnDriveSupport(bool swingLeft, float phase)
    {
        var timing = SupportTiming(!swingLeft);
        float load = Mathf.InverseLerp(0f, Mathf.Max(0.01f, timing.Flat), phase);
        float unload = Mathf.InverseLerp(timing.Heel, timing.Off, phase);
        return load * (1f - unload);
    }

    // 按承重脚和转向给侧向发力设定连续倍率。
    internal float GetLateralWeight(float signedTurn, bool swingLeft)
    {
        bool inside = swingLeft == (signedTurn > 0f);
        return Mathf.Lerp(1f, inside ? 0.9f : 1.1f, Mathf.Abs(signedTurn));
    }

    // 保留原走跑单步中的起步、发力和卸力曲线。
    internal float GetPhaseWeight(float phase)
    {
        float start = Running ? 0.85f : 1f;
        float drive = Running ? 1.25f : 1.1f;
        float release = Running ? 0.75f : 0.9f;
        if (phase < 0.15f)
            return Mathf.Lerp(start, drive, phase / 0.15f);
        if (phase < 0.5f)
            return Mathf.Lerp(drive, 1f, (phase - 0.15f) / 0.35f);
        if (phase < 0.8f)
            return Mathf.Lerp(1f, release, (phase - 0.5f) / 0.3f);
        return Mathf.Lerp(release, start, (phase - 0.8f) / 0.2f);
    }
}
