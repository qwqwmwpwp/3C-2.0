using System;
using UnityEngine;

// 接管地面速度和面向，按输入安排有限短步、持续走跑及制动后的最后落脚。
public sealed class MoveBehavior : BehaviorBase
{
    private const float Epsilon = 0.0001f;
    private readonly IMoveIntent intent;
    private readonly IMovePress press;
    private readonly GroundMovementMotor motor;
    private readonly GroundMoveSettings settings;
    internal GroundGait Gait { get; }

    private ulong consumed;
    private bool started, braking, brakingFromRun;
    private bool gatheredLeft, gatheredRight;
    private Vector3? queued;
    private float queuedAtAngle; // 末段新点按开始时，本步已经花掉的转角。
    private Quaternion queuedPressFacing; // 用按下当时的朝向判断短步余量，换脚时身体可能已经转过。
    private Vector3 stepDirection;
    private GroundTurnStep turn;
    private Quaternion tapFacing;
    private float tapDistance;
    private Transform tapFrame;
    private Vector3 tapOrigin;
    private double tapUntil;
    private double? settledSince;

    private bool Held => intent.WorldMoveIntent.sqrMagnitude > Epsilon * Epsilon;
    private bool NewPress => press != null && press.PressSequence != consumed;
    private bool Stopped => settledSince.HasValue && Time.timeAsDouble - settledSince.Value >= settings.SettleSeconds
        && !turn.HasTurnMomentum && motor.PendingVelocityChange.sqrMagnitude <= Epsilon * Epsilon && !motor.HasPendingGroundRotation;

    // 独立创建移动行为时使用默认素材标定和角色地面层。
    public MoveBehavior(IMoveIntent intent, GroundMovementMotor motor, GroundMoveSettings settings)
        : this(intent, motor, settings, null) { }

    // 绑定角色共享的步态，使移动及待机显示相同的双脚接触。
    internal MoveBehavior(IMoveIntent intent, GroundMovementMotor motor, GroundMoveSettings settings, GroundGait gait)
        : base(BehaviorParts.LowerBody)
    {
        this.intent = intent ?? throw new ArgumentNullException(nameof(intent));
        this.motor = motor != null ? motor : throw new ArgumentNullException(nameof(motor));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        press = intent as IMovePress;
        Gait = gait ?? new GroundGait(settings, new LocomotionAnimationSettings(), motor, new FootGroundProbe(motor));
    }

    // 当前有持续方向或尚未消费的短按时申请接管，判断阶段保留请求。
    public override bool CanEnter() => Held || NewPress;

    // 正常退出同时等待刚体停稳与末步落地，其他行为仍可正式打断移动。
    public override bool CanExit(BehaviorExitRequest request) => request.IsInterruption ||
        (!CanEnter() && !queued.HasValue && (!started || (!Gait.Moving && Stopped)));

    // 进入时保留已记录的按下和待机脚位。
    protected override void OnStart()
    {
        turn = default;
        started = braking = brakingFromRun = false;
        gatheredLeft = gatheredRight = false;
        queued = null;
        settledSince = null;
    }

    // 先消费本次输入，再计算物理控制，最后用同一运动规则规划落脚。
    public override void Update()
    {
        if (!motor.TryGetGround(out Vector3 normal, out Vector3 actual))
        {
            DiscardControl();
            return;
        }

        bool pressed = NewPress;
        Vector3 pressInput = pressed ? press.PressInput : Vector3.zero;
        Vector3 direction = Held ? intent.WorldMoveIntent.normalized : pressed ? pressInput.normalized : stepDirection;
        if (pressed)
            consumed = press.PressSequence;
        if (!started)
        {
            if (!Held && !pressed)
                return;
            started = true;
            Gait.Start(direction);
            BeginTurn(direction, motor.CurrentOrPendingRotation, true);
        }
        else if (pressed || (Held && !Gait.Moving))
        {
            if (!Gait.Moving)
            {
                Gait.Continue(true, motor.CurrentOrPendingRotation);
                BeginTurn(direction, motor.CurrentOrPendingRotation, true);
            }
            else if (Gait.Phase < GroundFootsteps.FreezePhase)
            {
                // 早期连点共享本步的原始位移预算，方向可以更新。
                if (Time.timeAsDouble >= tapUntil)
                    BeginTap(direction, motor.CurrentOrPendingRotation);
            }
            else
            {
                queued = direction;
                queuedAtAngle = turn.UsedAngle;
                queuedPressFacing = motor.CurrentOrPendingRotation;
            }
        }
        // 按下沿在真实控制中只消费一次，预测复制已经取得的角速度。
        turn.SetPull(Held ? intent.WorldMoveIntent : Vector3.zero, pressInput, motor.CurrentOrPendingRotation, settings);
        if (Held || pressed)
        {
            // 鞋底落点冻结后身体仍能转向，短步平移预算独立于身体朝向的响应速度。
            if (queued.HasValue)
            {
                queued = direction;
                tapDistance = Mathf.Min(tapDistance, TapAllowance(direction, queuedPressFacing));
            }
            if (Gait.Phase < GroundFootsteps.FreezePhase)
            {
                stepDirection = direction;
                tapDistance = TapAllowance(direction, tapFacing);
            }
        }

        float remaining = RemainingTap(normal);
        bool shouldBrake = !Held && remaining <= 0f;
        if (shouldBrake && !braking)
        {
            brakingFromRun = Gait.Running;
            motor.ClearPendingGroundVelocity();
        }
        if (!shouldBrake)
            brakingFromRun = false;
        if (Held)
            gatheredLeft = gatheredRight = false;
        braking = shouldBrake;
        float stopSpeed = Mathf.Max(Epsilon, settings.StopSpeed);
        if (braking && actual.magnitude < stopSpeed)
            settledSince ??= Time.timeAsDouble;
        else
            settledSince = null;

        Vector3 initial = actual + Vector3.ProjectOnPlane(motor.PendingVelocityChange, normal);
        Quaternion initialFacing = motor.CurrentOrPendingRotation;
        Vector3 velocity = initial;
        Quaternion facing = initialFacing;
        TickSteps(ref velocity, ref facing, normal, actual.magnitude, Time.deltaTime);
        if (braking && initial.magnitude < stopSpeed)
            velocity = Vector3.zero;
        if ((velocity - initial).sqrMagnitude > 0f)
            motor.AddGroundVelocityChange(velocity - initial);
        if (!initialFacing.Equals(facing))
            motor.SetPendingRotation(facing);
    }

    // 换脚时承接转速；只有新的有效按下才重开相对支撑面的短步平移预算。
    private void BeginTurn(Vector3 direction, Quaternion facing, bool newPress, float prepaidAngle = 0f)
    {
        stepDirection = direction;
        turn.Begin(true, Gait.SwingLeft, prepaidAngle);
        if (newPress)
            BeginTap(direction, facing);
    }

    // 直向点按可以走完短步，角度越大余量越少；达到转身角时松手即停止平移驱动。
    private float TapAllowance(Vector3 direction, Quaternion facing)
    {
        float angle = Vector3.Angle(facing * Vector3.forward, direction);
        float pivot = Mathf.Clamp(settings.PivotAngle, 10f, 120f);
        float straight = Mathf.Min(25f, pivot * 0.5f);
        return settings.TapDistance * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(pivot, straight, angle));
    }

    // 给有效点按分配有限根位移，支撑平台移动时起点随平台变换。
    private void BeginTap(Vector3 direction, Quaternion facing)
    {
        gatheredLeft = gatheredRight = false;
        stepDirection = direction.normalized;
        tapFacing = facing;
        tapDistance = TapAllowance(stepDirection, tapFacing);
        tapFrame = motor.SupportFrame;
        tapOrigin = tapFrame != null ? tapFrame.InverseTransformPoint(motor.PhysicalPosition) : motor.PhysicalPosition;
        tapUntil = Time.timeAsDouble + Mathf.Max(0.05f, settings.ShortStepSeconds) + Time.fixedDeltaTime;
        settledSince = null;
    }

    // 仅按已发生的物理位移扣除短步预算，到期后撤销被阻挡的剩余距离。
    private float RemainingTap(Vector3 normal)
    {
        if (Time.timeAsDouble >= tapUntil || tapFrame != motor.SupportFrame)
            return 0f;
        Vector3 origin = tapFrame != null ? tapFrame.TransformPoint(tapOrigin) : tapOrigin;
        float covered = Vector3.Dot(motor.PhysicalPosition - origin, Vector3.ProjectOnPlane(stepDirection, normal).normalized);
        return Mathf.Max(0f, tapDistance - Mathf.Max(0f, covered) - 0.003f);
    }

    // 由当前输入确定目标速度，松手时只为尚有余量的短步提供地面请求。
    private Vector3 VelocityRequest(Vector3 normal)
    {
        if (Held)
        {
            float speed = intent.RunRequested ? settings.RunSpeed : settings.WalkSpeed;
            return Vector3.ProjectOnPlane(intent.WorldMoveIntent, normal).normalized *
                (Mathf.Max(0f, speed) * Mathf.Clamp01(intent.WorldMoveIntent.magnitude));
        }
        return TapRequest(stepDirection, normal, RemainingTap(normal));
    }

    // 按短步剩余距离限制速度，预测接续点按时也采用同一制动距离。
    private Vector3 TapRequest(Vector3 direction, Vector3 normal, float remaining)
    {
        float tapSpeed = Mathf.Sqrt(2f * Mathf.Max(0.01f, settings.BrakingAcceleration) * remaining);
        return Vector3.ProjectOnPlane(direction, normal).normalized * Mathf.Min(settings.WalkSpeed, tapSpeed);
    }

    // 逐段消费帧时间；恰好在触地时切换支撑、转角额度和下一步的输入。
    private void TickSteps(ref Vector3 velocity, ref Quaternion facing, Vector3 normal, float actualSpeed, float dt)
    {
        float brakeDistance = actualSpeed * actualSpeed / (2f * Mathf.Max(0.01f, settings.BrakingAcceleration));
        Vector3 root = motor.PhysicalPosition;
        while (dt > 0f)
        {
            Vector3 request = VelocityRequest(normal);
            bool standing = !Gait.Moving && !(braking && TryGather(facing));
            turn.SupportTwist = Gait.Feet.SupportTwist(facing, turn.SupportTwist);
            float twistBefore = turn.SupportTwist; // 用本段累计的有符号转角，低帧率下一次掉头也能保留转向侧。
            if (standing)
            {
                IntegrateSegment(ref turn, ref velocity, ref facing, request, normal, dt, 1f, 0f, Gait.SwingLeft);
                Gait.Relax(dt, turn.SupportTwist - twistBefore);
                return;
            }
            bool pivot = turn.HasHeading && actualSpeed < settings.WalkSpeed * 0.3f &&
                (actualSpeed <= settings.StopSpeed || Mathf.Abs(turn.DesiredYaw(facing)) >= settings.PivotAngle);
            Gait.SetCadence(actualSpeed, braking, pivot, brakeDistance, brakingFromRun);
            if (Gait.Feet.NeedsForecast(Gait.Phase))
                PlanLanding(root, velocity, facing, request, normal);
            float slice = Gait.PhaseRate > 0f ? Mathf.Min(dt, Gait.RemainingSeconds) : dt;
            root += IntegrateSegment(ref turn, ref velocity, ref facing, request, normal, slice,
                Gait.Phase, Gait.PhaseRate, Gait.SwingLeft);
            Gait.FollowTurn(turn.SupportTwist - twistBefore, slice);
            if (!Gait.Advance(ref dt))
                return;

            if (queued.HasValue || Held)
            {
                Vector3 next = Held ? intent.WorldMoveIntent.normalized : queued.Value;
                bool tapped = queued.HasValue;
                float prepaidAngle = QueuedTurnCost(turn);
                queued = null;
                Gait.Continue(tapped && !(Held && intent.RunRequested && Gait.Running), facing);
                BeginTurn(next, tapped ? queuedPressFacing : facing, tapped, prepaidAngle);
                if (tapped)
                {
                    braking = false;
                    brakingFromRun = false;
                }
            }
            else
            {
                turn.Begin(false, Gait.SwingLeft);
                if (braking && brakeDistance > settings.TapDistance && !Gait.StopClip)
                    Gait.Continue(false, facing);
                else if (braking)
                    TryGather(facing);
            }
        }
    }

    // 本次末段点按提前转过的角度计入接续步，实控和预测共用同一预算。
    private float QueuedTurnCost(GroundTurnStep current) =>
        queued.HasValue ? Mathf.Max(0f, current.UsedAngle - queuedAtAngle) : 0f;

    // 复制当前单步预测触地和换重位置，预测不会消费真实输入、角度或脚位。
    private void PlanLanding(Vector3 root, Vector3 velocity, Quaternion facing, Vector3 request, Vector3 normal)
    {
        GroundTurnStep forecast = turn;
        float remaining = Mathf.Min(2f, Gait.RemainingSeconds);
        Vector3 travel = IntegrateSegment(ref forecast, ref velocity, ref facing, request, normal,
            remaining, Gait.Phase, Gait.PhaseRate, Gait.SwingLeft);
        Quaternion landingFacing = facing;
        bool nextPowered = queued.HasValue || Held;
        Vector3 direction = Held ? intent.WorldMoveIntent.normalized : queued.GetValueOrDefault();
        forecast.Begin(nextPowered, !Gait.SwingLeft, QueuedTurnCost(forecast));
        Vector3 nextRequest = Held ? request : Vector3.zero;
        if (!Held && queued.HasValue)
            nextRequest = TapRequest(direction, normal, TapAllowance(direction, queuedPressFacing));
        Vector3 follow = IntegrateSegment(ref forecast, ref velocity, ref facing, nextRequest, normal,
            Gait.SupportSeconds, 0f, Gait.PhaseRate, !Gait.SwingLeft);
        if (!Held && !braking)
        {
            float left = RemainingTap(normal);
            travel = Vector3.ClampMagnitude(travel, left);
            if (!queued.HasValue)
                follow = Vector3.ClampMagnitude(follow, Mathf.Max(0f, left - travel.magnitude));
        }
        float allowed = motor.ForecastTravelFraction(travel + follow);
        Gait.Feet.Plan(root + travel * allowed, landingFacing, follow * allowed, facing, Gait.NextLanding);
    }

    // 实际控制和落脚预测用相同子步积分，步相同时控制转角、速度和发力。
    private Vector3 IntegrateSegment(ref GroundTurnStep control, ref Vector3 velocity, ref Quaternion facing,
        Vector3 request, Vector3 normal, float seconds, float phase, float rate, bool swingLeft)
    {
        int slices = Mathf.Clamp(Mathf.CeilToInt(seconds / 0.02f), 1, 100);
        float dt = seconds / slices;
        bool runRequested = Held && intent.RunRequested;
        Vector3 travel = Vector3.zero;
        for (int i = 0; i < slices; i++)
        {
            Vector3 before = velocity;
            control.Integrate(ref velocity, ref facing, request, normal, Gait, settings, phase, swingLeft, runRequested, dt);
            travel += (before + velocity) * (0.5f * dt);
            phase = Mathf.Clamp01(phase + dt * rate);
            if (i + 1 < slices && control.CanCoast(velocity, request, facing))
                return travel + velocity * ((slices - i - 1) * dt);
        }
        return travel;
    }

    // 在真实停点复核两脚站距，每侧最多补一次，可行走面只有单脚宽时保留该支撑。
    private bool TryGather(Quaternion facing)
    {
        bool left = !Gait.SwingLeft;
        if (!CanGather(left, facing))
        {
            left = !left;
            if (!CanGather(left, facing))
                return false;
        }
        if (left)
            gatheredLeft = true;
        else
            gatheredRight = true;
        Gait.Gather(left, facing);
        turn.Begin(false, left);
        return true;
    }

    // 仅在另一脚能支撑且本脚确实偏离站姿时补步。
    private bool CanGather(bool left, Quaternion facing) => !(left ? gatheredLeft : gatheredRight) && Gait.Feet.NeedsGather(left, facing);

    // 自然结束时将双脚留给待机，正式打断时清除移动控制和旧请求。
    public override void End()
    {
        if (!Gait.Moving && Stopped)
            motor.EndGroundControl();
        else
            DiscardControl();
        started = false;
    }

    // 其他行为占有下半身时只作废脚位和旧输入，其物理请求仍由该行为管理。
    internal void ForgetInactiveInput()
    {
        if (press != null)
            consumed = press.PressSequence;
        Gait.Clear();
    }

    // 离地或停用时释放本行为提交的控制和输入积压。
    internal void DiscardControl()
    {
        ForgetInactiveInput();
        turn = default;
        queued = null;
        tapUntil = 0d;
        started = braking = false;
        settledSince = null;
        motor.EndGroundControl();
    }
}
