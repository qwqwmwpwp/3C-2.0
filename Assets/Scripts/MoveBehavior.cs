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

    // 末步落地后留一次更新按最终脚位复查收步；其他行为仍可随时打断。
    public override bool CanExit(BehaviorExitRequest request) => request.IsInterruption ||
        (!CanEnter() && !queued.HasValue && (!started || (!Gait.Moving && !Gait.LandedThisFrame && Stopped)));

    // 进入时保留已记录的按下和待机脚位。
    protected override void OnStart()
    {
        turn = default;
        started = braking = brakingFromRun = false;
        gatheredLeft = gatheredRight = false;
        queued = null;
        settledSince = null;
    }

    // 消费本次输入，逐步推进地面控制和换脚。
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
                Gait.Continue(true);
                BeginTurn(direction, motor.CurrentOrPendingRotation, true);
            }
            else if (Gait.Phase < GroundGait.LateStepPhase)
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
        // 每次按下只向转向控制提交一次。
        turn.SetPull(Held ? intent.WorldMoveIntent : Vector3.zero, pressInput, motor.CurrentOrPendingRotation, settings);
        if (Held || pressed)
        {
            // 末段新按下的方向可以变化，短步额度仍以按下时的身体朝向为准。
            if (queued.HasValue)
            {
                queued = direction;
                tapDistance = Mathf.Min(tapDistance, TapAllowance(direction, queuedPressFacing));
            }
            if (Gait.Phase < GroundGait.LateStepPhase)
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

    // 按短步剩余距离限制目标速度。
    private Vector3 TapRequest(Vector3 direction, Vector3 normal, float remaining)
    {
        float tapSpeed = Mathf.Sqrt(2f * Mathf.Max(0.01f, settings.BrakingAcceleration) * remaining);
        return Vector3.ProjectOnPlane(direction, normal).normalized * Mathf.Min(settings.WalkSpeed, tapSpeed);
    }

    // 逐段消费帧时间；恰好在触地时切换支撑、转角额度和下一步的输入。
    private void TickSteps(ref Vector3 velocity, ref Quaternion facing, Vector3 normal, float actualSpeed, float dt)
    {
        float brakeDistance = actualSpeed * actualSpeed / (2f * Mathf.Max(0.01f, settings.BrakingAcceleration));
        while (dt > 0f)
        {
            Vector3 request = VelocityRequest(normal);
            bool standing = !Gait.Moving && !(braking && TryGather(facing));
            turn.SupportTwist = Gait.Feet.SupportTwist(facing, turn.SupportTwist);
            float twistBefore = turn.SupportTwist; // 用本段累计的有符号转角，低帧率下一次掉头也能保留转向侧。
            if (standing)
            {
                IntegrateSegment(ref velocity, ref facing, request, normal, dt);
                Gait.Relax(dt, turn.SupportTwist - twistBefore);
                return;
            }
            bool pivot = turn.HasHeading && actualSpeed < settings.WalkSpeed * 0.3f &&
                (actualSpeed <= settings.StopSpeed || Mathf.Abs(turn.InputYawError(facing)) >= settings.PivotAngle);
            Gait.SetCadence(actualSpeed, braking, pivot, brakeDistance, brakingFromRun);
            float slice = Gait.PhaseRate > 0f ? Mathf.Min(dt, Gait.RemainingSeconds) : dt;
            IntegrateSegment(ref velocity, ref facing, request, normal, slice);
            Gait.FollowTurn(turn.SupportTwist - twistBefore, slice);
            if (!Gait.Advance(ref dt))
                return;

            if (queued.HasValue || Held)
            {
                Vector3 next = Held ? intent.WorldMoveIntent.normalized : queued.Value;
                bool tapped = queued.HasValue;
                float prepaidAngle = tapped ? Mathf.Max(0f, turn.UsedAngle - queuedAtAngle) : 0f;
                queued = null;
                Gait.Continue(tapped && !(Held && intent.RunRequested && Gait.Running));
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
                    Gait.Continue(false);
                else if (braking)
                    TryGather(facing);
            }
        }
    }

    // 逐子步推进身体，把同一段平均切向速度和有符号转角交给当时的摆动脚。
    private void IntegrateSegment(ref Vector3 velocity, ref Quaternion facing,
        Vector3 request, Vector3 normal, float seconds)
    {
        int slices = Mathf.Clamp(Mathf.CeilToInt(seconds / 0.02f), 1, 100);
        float dt = seconds / slices;
        bool runRequested = Held && intent.RunRequested;
        float phase = Gait.Moving ? Gait.Phase : 1f;
        for (int i = 0; i < slices; i++)
        {
            Vector3 before = velocity;
            float twistBefore = turn.SupportTwist;
            turn.Integrate(ref velocity, ref facing, request, normal, Gait, settings, phase, Gait.SwingLeft, runRequested, dt);
            if (Gait.Moving)
            {
                float endPhase = Mathf.Clamp01(phase + dt * Gait.PhaseRate);
                Gait.GuideSwing((before + velocity) * 0.5f, facing, normal, turn.SupportTwist - twistBefore, phase, endPhase, dt);
                phase = endPhase;
            }
        }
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
        Gait.Gather(left);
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
