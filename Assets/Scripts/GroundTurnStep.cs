using UnityEngine;

// 保存主动步尚可使用的转角与发力条件，预测时复制同一份值状态。
internal struct GroundTurnStep
{
    private const float MaxDriveLead = 30f; // 主动新增的地面速度允许领先身体的角度。
    private const float TapPullSpeed = 84f; // 极短点按的初始角速度及松手瞬间的余转上限，度/秒。
    private const float ReleaseSeconds = 0.075f; // 松手后角速度自然衰减的时间常数。
    private Vector3 heldInput;
    private float usedAngle, prepaidAngle, angularSpeed, side;
    internal float UsedAngle => usedAngle;
    internal float SupportTwist; // 正值表示身体相对已踩实的支撑向右转。
    private float previousDrive, stepDrive;
    private bool active;

    internal bool HasHeading => heldInput.sqrMagnitude > 0f;
    internal bool HasTurnMomentum => Mathf.Abs(angularSpeed) > 0.5f;

    // 只有主动换步才开放新额度，收步沿用上一步剩余额度，让已经产生的角速度消散。
    internal void Begin(bool powered, bool swingLeft, float alreadyTurned = 0f)
    {
        previousDrive = active ? stepDrive : 1f;
        stepDrive = 1f;
        if (powered)
        {
            usedAngle = 0f;
            prepaidAngle = alreadyTurned;
        }
        SupportTwist = 0f;
        active = powered;
        if (side == 0f)
            side = swingLeft ? -1f : 1f;
        if (!powered)
            heldInput = Vector3.zero;
    }

    // 持续输入直接施力，帧间已松开的点按只给一次小冲量，松手即限制余转。
    internal void SetPull(Vector3 held, Vector3 pressed, Quaternion facing, GroundMoveSettings settings)
    {
        float tapLimit = Mathf.Clamp(settings.TurnDegreesPerSecond, 0f, TapPullSpeed);
        if (HasHeading && held.sqrMagnitude == 0f)
            angularSpeed = Mathf.Clamp(angularSpeed, -tapLimit, tapLimit);
        heldInput = held;
        if (HasHeading || pressed.sqrMagnitude > 0f)
            active = true;
        if (HasHeading || pressed.sqrMagnitude == 0f)
            return;
        float yaw = TurnAngle(facing * Vector3.forward, pressed, Vector3.up);
        float pull = Mathf.Clamp(yaw / 75f, -1f, 1f) * Mathf.Clamp01(pressed.magnitude);
        angularSpeed = Mathf.Clamp(angularSpeed + pull * tapLimit, -tapLimit, tapLimit);
    }

    // 近乎正后方时沿用已选侧，使身体和行进路线从同一侧掉头。
    private float TurnAngle(Vector3 from, Vector3 to, Vector3 axis)
    {
        from = Vector3.ProjectOnPlane(from, axis);
        to = Vector3.ProjectOnPlane(to, axis);
        float angle = Mathf.Atan2(Vector3.Dot(axis, Vector3.Cross(from, to)), Vector3.Dot(from, to)) * Mathf.Rad2Deg;
        if (Mathf.Abs(angle) >= 165f && Mathf.Sign(angle) != side)
            return side * (360f - Mathf.Abs(angle));
        return angle;
    }

    // 返回持续输入相对身体的水平偏角，松手即解除方向牵引。
    internal float DesiredYaw(Quaternion facing) =>
        HasHeading ? TurnAngle(facing * Vector3.forward, heldInput, Vector3.up) : 0f;

    // 按转角插值走路和起步目标速度的保留比例。
    private static float WalkSpeedFraction(float angle)
    {
        if (angle <= 45f)
            return Mathf.Lerp(1f, 0.9f, Mathf.InverseLerp(20f, 45f, angle));
        if (angle <= 90f)
            return Mathf.Lerp(0.9f, 0.65f, Mathf.InverseLerp(45f, 90f, angle));
        if (angle <= 135f)
            return Mathf.Lerp(0.65f, 0.3f, Mathf.InverseLerp(90f, 135f, angle));
        return Mathf.Lerp(0.3f, 0f, Mathf.InverseLerp(135f, 170f, angle));
    }

    // 由现有角速度和剩余偏角解析推进加速、匀速和制动，跨帧或换脚都在同一条曲线上。
    private float AdvanceHeldTurn(float yaw, GroundMoveSettings settings, float dt)
    {
        float strength = Mathf.Clamp01(heldInput.magnitude);
        float maxRate = Mathf.Max(0f, settings.TurnDegreesPerSecond) * strength;
        float distance = Mathf.Abs(yaw);
        if (distance < 0.0001f || maxRate == 0f)
        {
            angularSpeed = 0f;
            return 0f;
        }

        float sign = Mathf.Sign(yaw);
        float acceleration = Mathf.Max(1f, settings.TurnAcceleration) * strength * strength;
        float brakingRate = Mathf.Sqrt(2f * acceleration * distance);
        float rate = Mathf.Clamp(sign * angularSpeed, -maxRate, Mathf.Min(maxRate, brakingRate));
        float peak = Mathf.Min(maxRate, Mathf.Sqrt(acceleration * distance + 0.5f * rate * rate));
        float rampTime = Mathf.Max(0f, (peak - rate) / acceleration);
        if (dt < rampTime)
        {
            angularSpeed = sign * (rate + acceleration * dt);
            return sign * (rate + 0.5f * acceleration * dt) * dt;
        }

        float rampDistance = (rate + peak) * 0.5f * rampTime;
        float brakeDistance = peak * peak / (2f * acceleration);
        float cruiseTime = Mathf.Max(0f, distance - rampDistance - brakeDistance) / peak;
        float afterRamp = dt - rampTime;
        if (afterRamp < cruiseTime)
        {
            angularSpeed = sign * peak;
            return sign * (rampDistance + peak * afterRamp);
        }
        float remainingRate = Mathf.Max(0f, peak - acceleration * (afterRamp - cruiseTime));
        angularSpeed = sign * remainingRate;
        return sign * (distance - remainingRate * remainingRate / (2f * acceleration));
    }

    // 按住时身体连续转向，松手后的余转受本步剩余额度、承重脚和冻结落点约束。
    private void Rotate(ref Quaternion facing, GroundMoveSettings settings, GroundGait gait,
        float phase, bool swingLeft, float dt)
    {
        float delta;
        if (HasHeading)
        {
            delta = AdvanceHeldTurn(DesiredYaw(facing), settings, dt);
        }
        else
        {
            if (!HasTurnMomentum)
            {
                angularSpeed = 0f;
                return;
            }
            float oldRate = angularSpeed;
            angularSpeed = oldRate * Mathf.Exp(-dt / ReleaseSeconds);
            delta = (oldRate - angularSpeed) * ReleaseSeconds;
            float limit = Mathf.Clamp(settings.TurnPerStep, 1f, 120f);
            float room = Mathf.Max(0f, limit - prepaidAngle - usedAngle);
            room = Mathf.Min(room, Mathf.Max(0f, limit - Mathf.Sign(delta) * SupportTwist));
            if (phase >= GroundFootsteps.FreezePhase && gait.Phase >= GroundFootsteps.FreezePhase)
                room = Mathf.Min(room, gait.Feet.LandingTurnRoom(facing, Mathf.Sign(delta), swingLeft));
            if (Mathf.Abs(delta) > room)
            {
                delta = Mathf.Clamp(delta, -room, room);
                angularSpeed = dt > 0f ? delta / dt : 0f;
            }
        }
        if (Mathf.Abs(delta) < 0.00001f)
            return;
        facing = Quaternion.AngleAxis(delta, Vector3.up) * facing;
        usedAngle += Mathf.Abs(delta);
        SupportTwist += delta;
        if (Mathf.Abs(angularSpeed) > 1f)
            side = Mathf.Sign(delta);
    }

    // 判断剩余子步是否会保持匀速直行，使实际积分和长程预测都能直接计距。
    internal bool CanCoast(Vector3 velocity, Vector3 request, Quaternion facing)
    {
        if ((velocity - request).sqrMagnitude > 1e-10f || Mathf.Abs(angularSpeed) > 0.001f)
            return false;
        if (HasHeading && Mathf.Abs(DesiredYaw(facing)) > 0.01f)
            return false;
        return request.sqrMagnitude == 0f || (previousDrive >= 1f && stepDrive >= 1f);
    }

    // 先推进朝向，再按步态推进地面速度，松开跑步或移动后按普通制动规则收步。
    internal void Integrate(ref Vector3 velocity, ref Quaternion facing, Vector3 request, Vector3 normal,
        GroundGait gait, GroundMoveSettings settings, float phase, bool swingLeft, bool runRequested, float dt)
    {
        Rotate(ref facing, settings, gait, phase, swingLeft, dt);
        float speed = velocity.magnitude;
        float threshold = Mathf.Max(0.001f, settings.StopSpeed);
        Vector3 desired = request.normalized;
        Vector3 reference = speed > 0.0001f ? velocity / speed : desired;
        Vector3 forward = Vector3.ProjectOnPlane(facing * Vector3.forward, normal).normalized;
        if (runRequested && HasHeading && speed > threshold && (gait.Running || speed > settings.RunEnterSpeed))
        {
            velocity = SteerRun(reference, speed, request, normal, forward, gait, settings, phase, swingLeft, dt);
            return;
        }
        float signedAlignment = Vector3.SignedAngle(forward, desired, normal);
        float alignment = Mathf.Abs(signedAlignment);
        float drive = 1f;
        float steeringGrip = 1f;
        if (request.sqrMagnitude > 0f)
        {
            float corner = Vector3.Angle(speed >= threshold ? reference : forward, desired);
            float cornerDrive = WalkSpeedFraction(corner);
            stepDrive = Mathf.Min(stepDrive, cornerDrive);
            float support = Mathf.Lerp(previousDrive, stepDrive, gait.LoadWeight(swingLeft, phase));
            drive = Mathf.Min(cornerDrive, support);
            float sharpness = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(20f, 90f, alignment));
            float grip = gait.TurnDriveSupport(swingLeft, phase);
            steeringGrip = Mathf.Lerp(1f, Mathf.Lerp(0.15f, 0.5f, grip), sharpness);
            steeringGrip *= Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(140f, 85f, alignment));
        }

        Vector3 target = request * drive;
        float targetAlong = Vector3.Dot(target, reference);
        float along = Mathf.Max(0f, targetAlong) - speed;
        if (along > 0f)
            along *= steeringGrip;
        Vector3 lateral = (target - reference * targetAlong) * steeringGrip;
        float acceleration = along < 0f ? settings.BrakingAcceleration : settings.DriveAcceleration;
        float load = along / Mathf.Max(0.01f, acceleration);
        float turn = Vector3.Dot(normal, Vector3.Cross(reference, desired));
        float sideForce = Mathf.Max(0.01f, settings.LateralAcceleration * gait.GetLateralWeight(turn, swingLeft));
        float required = Mathf.Sqrt(load * load + lateral.sqrMagnitude / (sideForce * sideForce));
        float available = gait.GetPhaseWeight(phase) * dt;
        float scale = required > available ? available / required : 1f;
        Vector3 braked = velocity + reference * (Mathf.Min(0f, along) * scale);
        Vector3 push = (reference * Mathf.Max(0f, along) + lateral) * scale;
        // 只约束新增推力，不裁掉已经存在的惯性，也不把输入推向角色面朝的方向。
        if (alignment > MaxDriveLead && push.sqrMagnitude > 0f)
        {
            float sideOfBody = Mathf.Sign(signedAlignment);
            Vector3 edge = Quaternion.AngleAxis(sideOfBody * MaxDriveLead, normal) * forward;
            Vector3 outward = Vector3.Cross(normal, edge) * sideOfBody;
            float extra = Vector3.Dot(push, outward);
            float room = Mathf.Max(0f, threshold - Vector3.Dot(braked, outward));
            if (extra > room)
                push *= room / extra;
        }
        velocity = braked + push;
    }

    // 跑步时分别计算速率和弧线转角，横向发力只弯折已有速度，急转仍能连续迈跑步。
    private Vector3 SteerRun(Vector3 course, float speed, Vector3 request, Vector3 normal, Vector3 forward,
        GroundGait gait, GroundMoveSettings settings, float phase, bool swingLeft, float dt)
    {
        float corner = TurnAngle(course, request, normal);
        float loss = Mathf.Clamp(settings.RunTurnSpeedLoss, 0f, 0.3f) * Mathf.SmoothStep(0f, 1f, Mathf.Abs(corner) / 180f);
        float targetSpeed = request.magnitude * (1f - loss);
        float available = gait.GetPhaseWeight(phase) * dt;
        float acceleration = targetSpeed < speed ? settings.BrakingAcceleration : settings.DriveAcceleration;
        float nextSpeed = Mathf.MoveTowards(speed, targetSpeed, Mathf.Max(0.01f, acceleration) * available);

        float sign = Mathf.Sign(corner);
        float bodyAhead = TurnAngle(course, forward, normal) * sign;
        float room = Mathf.Max(0f, MaxDriveLead + bodyAhead);
        float grip = Mathf.Lerp(0.75f, 1f, gait.TurnDriveSupport(swingLeft, phase));
        float lateral = settings.LateralAcceleration * gait.GetLateralWeight(sign, swingLeft) * grip;
        float lateralRoom = Mathf.Max(0f, lateral) * available / speed * Mathf.Rad2Deg;
        float turn = Mathf.Min(Mathf.Abs(corner), Mathf.Min(room, lateralRoom));
        return (Quaternion.AngleAxis(sign * turn, normal) * course) * nextSpeed;
    }
}
