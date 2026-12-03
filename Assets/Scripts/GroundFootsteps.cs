using UnityEngine;

// 本帧叠加在原动画鞋底上的偏移、偏航及独立的地形滚脚权重。
internal struct GroundFootPose
{
    internal Vector3 Offset;
    internal float Yaw, LegYaw, TiltWeight, Roll;
}

// 依据单步内的实际转角规划有限偏移，分开维护预测落点和每只脚真正踩实的位置。
internal sealed class GroundFootsteps
{
    internal const float FreezePhase = 0.72f;

    // 保存行为可用的地面支撑和跨摆动、承重交接的连续偏移。
    private sealed class Foot
    {
        internal FootContact Support;
        internal bool Observed, Capture, Landing, Replanting;
        internal Vector3 Entry, Applied; // 角色局部水平轴，单位为世界米。
        internal float EntryYaw, AppliedYaw, PlantBodyAngle;
        internal float Roll, LegYaw, EntryRoll, LastSupportTwist, ReplantPhase;

        // 保存上一阶段实际使用的偏移，使新阶段从同一姿势开始。
        internal void Handover()
        {
            Entry = Applied;
            EntryYaw = AppliedYaw;
            EntryRoll = Roll;
            Capture = false;
        }

        // 丢弃已失效的地面引用和视觉修正。
        internal void Clear()
        {
            Support = default;
            Observed = Capture = Landing = Replanting = false;
            Roll = LegYaw = EntryRoll = LastSupportTwist = ReplantPhase = 0f;
            Entry = Applied = Vector3.zero;
            EntryYaw = AppliedYaw = 0f;
        }
    }

    private readonly GroundMovementMotor motor;
    private readonly GroundMoveSettings settings;
    internal readonly FootGroundProbe Probe;
    private readonly Foot left = new Foot(), right = new Foot();
    private bool swingLeft, nextLeft = true, hasForecast;
    private Transform liftFrame;
    private Vector3 liftForward, supportTravel, supportHeading;
    private float turn, idleRelease;
    private FootContact plannedLanding;
    private float landingRootFromShoe, landingYawAllowance;
    private Vector3 swingOffset;
    private float swingYaw;
    internal bool Tracking { get; private set; }
    internal bool Ready => left.Support.Valid || right.Support.Valid;

    // 绑定角色脚下的物理场景和匹配上限。
    internal GroundFootsteps(GroundMovementMotor motor, GroundMoveSettings settings, FootGroundProbe probe)
    {
        this.motor = motor;
        this.settings = settings;
        Probe = probe;
    }

    // 初始站位提供与视觉 IK 无关的行为支撑，动画求值后会以实际鞋底位置替换。
    internal void Stand()
    {
        if (NearBody(left.Support) || NearBody(right.Support))
            return;
        Clear();
        Tracking = true;
        Transform root = motor.transform;
        float width = Mathf.Max(0.03f, settings.StanceHalfWidth);
        Probe.TryContact(root.position + root.rotation * new Vector3(-width, 0f, 0.24f), root.forward, out left.Support);
        Probe.TryContact(root.position + root.rotation * new Vector3(width, 0f, -0.24f), root.forward, out right.Support);
    }

    // 校验原支撑仍位于角色附近，传送和地面销毁后重新建脚位。
    private bool NearBody(FootContact foot) => foot.Valid && (foot.Point - motor.transform.position).sqrMagnitude < 1.44f;

    // 先考虑当前站姿的支撑和目标方向，再决定第一只摆动脚。
    internal bool ChooseLeft(Vector3 direction)
    {
        if (!left.Support.Valid || !right.Support.Valid)
            return !left.Support.Valid;
        float side = Vector3.Dot(direction, motor.transform.right);
        if (Mathf.Abs(side) > 0.45f)
            return side < 0f;
        float front = Vector3.Dot(left.Support.Point - right.Support.Point, direction);
        return Mathf.Abs(front) > 0.04f ? front < 0f : nextLeft;
    }

    // 在支撑物的坐标系记录抬脚朝向，站在转台上不会凭平台旋转产生转向偏移。
    internal void Begin(bool leftSwings, Quaternion facing)
    {
        swingLeft = leftSwings;
        nextLeft = !leftSwings;
        Foot swing = swingLeft ? left : right;
        swing.Handover();
        swing.Replanting = swing.Landing = false;
        liftFrame = motor.SupportFrame;
        Vector3 forward = facing * Vector3.forward;
        liftForward = liftFrame ? liftFrame.InverseTransformDirection(forward) : forward;
        plannedLanding = default;
        hasForecast = false;
        swingOffset = Vector3.zero;
        turn = swingYaw = idleRelease = 0f;
    }

    // 临近落地时保留支撑面上的既定落点，身体仍可独立调整朝向。
    internal bool NeedsForecast(float phase) => !hasForecast || phase < FreezePhase;

    // 将触地后承重期间的位移、朝向转换到预计触地身体坐标，末段冻结已形成的趋势。
    internal void Plan(Vector3 landingRoot, Quaternion landingFacing, Vector3 followTravel, Quaternion followFacing,
        FootLanding authored)
    {
        Vector3 forward = landingFacing * Vector3.forward;
        Vector3 start = liftFrame ? liftFrame.TransformDirection(liftForward) : liftForward;
        turn = Vector3.SignedAngle(Vector3.ProjectOnPlane(start, Vector3.up), forward, Vector3.up);
        Quaternion inverse = Quaternion.Inverse(landingFacing);
        supportTravel = inverse * Vector3.ProjectOnPlane(followTravel, Vector3.up);
        supportHeading = inverse * (followFacing * Vector3.forward);
        hasForecast = true;
        // FootContact 将预计鞋底位置和鞋尖存入落点所属表面的局部坐标。
        Vector3 fromRoot = authored.Offset + swingOffset;
        Vector3 projected = landingRoot + landingFacing * fromRoot;
        Vector3 shoeForward = landingFacing * (Quaternion.AngleAxis(authored.Yaw + swingYaw, Vector3.up) * Vector3.forward);
        if (Probe.TryContact(projected, shoeForward, out plannedLanding))
        {
            landingRootFromShoe = Vector3.SignedAngle(Vector3.ProjectOnPlane(plannedLanding.Forward, Vector3.up), forward, Vector3.up);
            // 额外转身造成的鞋底偏差是以身体为圆心的弦长，限于本角色允许的脚部修正范围。
            float reach = Mathf.Min(settings.StandingReach, settings.TurnFootBias);
            float radius = Mathf.Max(0.001f, fromRoot.magnitude);
            landingYawAllowance = 2f * Mathf.Asin(Mathf.Clamp01(reach / (2f * radius))) * Mathf.Rad2Deg;
        }
    }

    // 扣除偏离原落地朝向的转角；往足印可达范围内转回时仍可立即响应。
    internal float LandingTurnRoom(Quaternion facing, float side, bool leftSwings)
    {
        if (!plannedLanding.Valid || swingLeft != leftSwings)
            return 180f;
        Vector3 shoeForward = Vector3.ProjectOnPlane(plannedLanding.Forward, Vector3.up);
        Vector3 plannedForward = Quaternion.AngleAxis(landingRootFromShoe, Vector3.up) * shoeForward;
        float deviation = Vector3.SignedAngle(plannedForward, facing * Vector3.forward, Vector3.up);
        return Mathf.Max(0f, landingYawAllowance - side * deviation);
    }

    // 步相跨过触地时继承上一帧摆动修正，等鞋底踩实后再记录实际的支撑参考。
    internal void Land(bool oldFootUnloads)
    {
        left.Handover();
        right.Handover();
        Foot foot = swingLeft ? left : right;
        foot.Support = plannedLanding;
        foot.Observed = false;
        foot.Landing = plannedLanding.Valid;
        Foot oldSupport = swingLeft ? right : left;
        if ((oldFootUnloads || oldSupport.Roll > 0f) && oldSupport.Support.Valid)
        {
            oldSupport.Landing = false;
            oldSupport.Replanting = true;
            oldSupport.ReplantPhase = 0f;
        }
        idleRelease = 0f;
    }

    // 站稳后按时间释放继承的落脚偏移，待机仍可对明显漂移提供轻量修正。
    internal void Relax(float dt) => idleRelease = Mathf.MoveTowards(idleRelease, 1f, dt * 5f);

    // 停稳后为明显过伸、交叉或仍扭着的脚补步，保留自然前后错步。
    internal bool NeedsGather(bool leftFoot, Quaternion facing)
    {
        FootContact foot = (leftFoot ? left : right).Support;
        if (!foot.Valid || !(leftFoot ? right : left).Support.Valid)
            return false;
        Foot planted = leftFoot ? left : right;
        if (planted.Observed)
        {
            Vector3 baseline = Quaternion.AngleAxis(planted.PlantBodyAngle, Vector3.up) * foot.Forward;
            if (Vector3.Angle(Vector3.ProjectOnPlane(baseline, Vector3.up), facing * Vector3.forward) > settings.PivotAngle)
                return true;
        }
        Vector3 local = Quaternion.Inverse(facing) * (foot.Point - motor.PhysicalPosition);
        float reach = Mathf.Max(0.12f, settings.StandingReach * 1.4f);
        return Mathf.Abs(local.z) > reach || Mathf.Abs(local.x) > reach ||
            (leftFoot ? -local.x : local.x) < -Mathf.Max(0.05f, settings.StanceHalfWidth * 0.65f);
    }

    // 左脚已经顺着减速方向踩实时允许接入已标定的跑停素材。
    internal bool FacesStopDirection(Quaternion facing) => left.Support.Valid &&
        Vector3.Angle(Vector3.ProjectOnPlane(left.Support.Forward, Vector3.up), facing * Vector3.forward) < 40f;

    // 读取承重脚自踩实以来的身体转角，鞋尖原有的内外八已在接触时扣除。
    internal float SupportTwist(Quaternion facing, float estimated)
    {
        Foot foot = swingLeft ? right : left;
        if (foot.Replanting || !foot.Observed || !foot.Support.Valid)
            return estimated;
        Vector3 planted = Quaternion.AngleAxis(foot.PlantBodyAngle, Vector3.up) * foot.Support.Forward;
        return Vector3.SignedAngle(Vector3.ProjectOnPlane(planted, Vector3.up), facing * Vector3.forward, Vector3.up);
    }

    // 依据动作阶段为本帧原动画计算增量，各阶段都不以旧的 IK 输出重新积分。
    internal GroundFootPose Evaluate(bool isLeft, Vector3 center, Vector3 heading, bool moving, float phase,
        LocomotionAnimationSettings.SupportTiming timing, FootLanding authored, float runWeight, float dt)
    {
        Foot foot = isLeft ? left : right;
        bool swing = moving && isLeft == swingLeft;
        float turning = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, 85f, Mathf.Abs(turn)));
        float straightCap = Mathf.Max(0f, settings.StraightFootBias);
        float cap = Mathf.Lerp(straightCap, Mathf.Max(straightCap, settings.TurnFootBias), turning);
        // 小腿每帧释放上次扭转；只有仍承重时新发生的相对转动才会继续扯动它。
        GroundFootPose pose = new GroundFootPose { TiltWeight = 1f, LegYaw = foot.LegYaw * Mathf.Exp(-dt / 0.09f) };
        if (swing)
            ApplySwing(foot, phase, authored, turning, cap, runWeight, dt, ref pose);
        else if (foot.Replanting)
            SettleUnloadedFoot(foot, dt, ref pose);
        else
            ApplySupport(foot, center, heading, moving, phase, timing, turning, cap, runWeight, ref pose);
        // 摆动末段保留高度弧线，只将水平位置和鞋尖引向固定落点，直到实际接触接管。
        if (swing && phase >= FreezePhase)
            MatchLanding(foot, plannedLanding, center, heading, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(FreezePhase, 1f, phase)));
        else if (!swing && foot.Landing)
            MatchLanding(foot, foot.Support, center, heading, 1f);
        foot.Roll = pose.Roll;
        foot.LegYaw = pose.LegYaw;
        pose.Offset = Vector3.ProjectOnPlane(motor.transform.rotation * foot.Applied, Vector3.up);
        pose.Yaw = foot.AppliedYaw;
        return pose;
    }

    // 接近单脚可扭转角度时逐渐松开原足印，使鞋底能随身体转向。
    private float PivotGrip(float angle)
    {
        float limit = Mathf.Clamp(settings.TurnPerStep, 1f, 120f);
        return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(limit * 0.75f, limit, Mathf.Abs(angle)));
    }

    // 使用支撑面上的落点校正鞋底；急转使旧鞋尖朝向不可达时，逐渐过渡到当前脚姿。
    private void MatchLanding(Foot foot, FootContact contact, Vector3 center, Vector3 heading, float weight)
    {
        if (!contact.Valid)
            return;
        Vector3 offset = Vector3.ProjectOnPlane(contact.Point - center, Vector3.up);
        Vector3 local = Quaternion.Inverse(motor.transform.rotation) * offset;
        float yaw = Vector3.SignedAngle(Vector3.ProjectOnPlane(heading, Vector3.up),
            Vector3.ProjectOnPlane(contact.Forward, Vector3.up), Vector3.up);
        weight *= PivotGrip(yaw);
        foot.Applied = Vector3.Lerp(foot.Applied, Vector3.ClampMagnitude(local, settings.StandingReach), weight);
        foot.AppliedYaw = Mathf.LerpAngle(foot.AppliedYaw, yaw, weight);
    }

    // 从旧支撑脚实际呈现的抬跟和扭转过渡到站稳，随后以新鞋姿重采接触。
    private void SettleUnloadedFoot(Foot foot, float dt, ref GroundFootPose pose)
    {
        foot.ReplantPhase = Mathf.MoveTowards(foot.ReplantPhase, 1f, dt / Mathf.Max(0.05f, settings.ShortStepSeconds));
        float carry = 1f - Mathf.SmoothStep(0f, 1f, foot.ReplantPhase);
        foot.Applied = foot.Entry * carry;
        foot.AppliedYaw = foot.EntryYaw * carry;
        pose.Roll = foot.EntryRoll * carry;
        foot.Capture = foot.ReplantPhase >= 1f;
    }

    // 保留动画的摆腿弧线，逐渐加入有限误差，临近落地时保持已形成的偏移。
    private void ApplySwing(Foot foot, float phase, FootLanding authored, float turning, float cap, float runWeight,
        float dt, ref GroundFootPose pose)
    {
        // 在同一个预计身体坐标系比较误差，已经随角色旋转的动画无需再转一次。
        if (hasForecast && phase < FreezePhase)
        {
            float followYaw = Vector3.SignedAngle(Vector3.forward, supportHeading, Vector3.up);
            Vector3 naturalMid = authored.MidSupport;
            float side = swingLeft ? -1f : 1f;
            float sideMargin = Mathf.Max(0f, settings.StanceHalfWidth * 0.45f - side * naturalMid.x);
            naturalMid.x += side * turning * sideMargin;
            Vector3 preferred = supportTravel + Quaternion.AngleAxis(followYaw, Vector3.up) * naturalMid;
            Vector3 error = Vector3.MoveTowards(preferred - authored.Offset, Vector3.zero, 0.02f);
            error.y = 0f;
            // 直走主要修正前后步幅，弯越紧才越允许调整侧向位置。
            error.x *= turning;
            Vector3 bias = Vector3.ClampMagnitude(error * Mathf.Lerp(0.18f, 0.45f, turning), cap);
            float yawError = Mathf.DeltaAngle(authored.Yaw, followYaw);
            float maxYaw = turning * Mathf.Max(0f, settings.TurnFootYaw);
            float yaw = Mathf.Clamp(Mathf.MoveTowards(yawError, 0f, 5f) * turning * 0.45f, -maxYaw, maxYaw);
            float response = 1f - Mathf.Exp(-16f * dt);
            swingOffset = Vector3.Lerp(swingOffset, bias, response);
            swingYaw = Mathf.Lerp(swingYaw, yaw, response);
        }
        float enter = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, FreezePhase, phase));
        foot.Applied = Vector3.Lerp(foot.Entry, swingOffset, enter);
        foot.AppliedYaw = Mathf.Lerp(foot.EntryYaw, swingYaw, enter);
        float lift = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.4f, phase));
        float approach = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.55f, 1f, phase));
        pose.TiltWeight = lift * (1f - runWeight) + approach;
        pose.Roll = foot.EntryRoll * (1f - enter);
        foot.Capture = false;
    }

    // 踩实时仅抵消超出容差的滑动，抬跟或身体扭转时逐步卸去影响。
    private void ApplySupport(Foot foot, Vector3 center, Vector3 heading, bool moving, float phase,
        LocomotionAnimationSettings.SupportTiming timing, float turning, float cap, float runWeight, ref GroundFootPose pose)
    {
        pose.Roll = moving ? Mathf.InverseLerp(timing.Heel, timing.Off, phase) : 0f;
        float carry = moving ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(timing.Flat, timing.Off, phase)) : 1f - idleRelease;
        foot.Applied = foot.Entry * carry;
        foot.AppliedYaw = foot.EntryYaw * carry;
        if (!foot.Support.Valid)
            foot.Observed = false;
        foot.Capture = !foot.Observed && (!moving || (phase >= timing.Flat && phase < timing.Heel));
        if (foot.Observed)
        {
            Vector3 drift = Quaternion.Inverse(motor.transform.rotation) * (foot.Support.Point - center);
            drift -= foot.Applied;
            drift.y = 0f;
            drift = Vector3.MoveTowards(drift, Vector3.zero, 0.008f);
            Vector3 planted = Vector3.ProjectOnPlane(foot.Support.Forward, Vector3.up);
            Vector3 plantFacing = Quaternion.AngleAxis(foot.PlantBodyAngle, Vector3.up) * planted;
            float twist = Vector3.SignedAngle(plantFacing, motor.transform.forward, Vector3.up);
            float grip = (1f - pose.Roll) * PivotGrip(twist);
            pose.Roll = 1f - grip;
            float turnWeight = Mathf.Max(turning, Mathf.InverseLerp(3f, 25f, Mathf.Abs(twist)));
            float supportReach = Mathf.Lerp(cap, Mathf.Max(cap, settings.StandingReach), turnWeight);
            Vector3 correction = Vector3.ClampMagnitude(drift * Mathf.Lerp(0.35f, 1f, turnWeight), supportReach);
            foot.Applied = Vector3.ClampMagnitude(foot.Applied + correction * grip, Mathf.Max(supportReach, foot.Entry.magnitude * carry));
            // 承重时保留踩实的鞋尖方向；抬跟后绕趾根释放，直行仍保留素材本身的滚脚。
            float toeError = Vector3.SignedAngle(Vector3.ProjectOnPlane(heading, Vector3.up), planted, Vector3.up);
            float yawLimit = Mathf.Max(settings.TurnFootYaw, settings.TurnPerStep);
            foot.AppliedYaw = Mathf.Lerp(foot.AppliedYaw, Mathf.Clamp(toeError, -yawLimit, yawLimit), grip * turnWeight);
            float change = Mathf.DeltaAngle(foot.LastSupportTwist, twist);
            foot.LastSupportTwist = twist;
            pose.LegYaw = Mathf.Clamp(pose.LegYaw - change * 0.45f * grip, -settings.ShinTwist, settings.ShinTwist);
        }
        pose.TiltWeight = 1f - pose.Roll * runWeight;
    }

    // 离开原支撑面时解除水平防滑，下一次踩实会在新表面重新采集。
    internal bool LostSupport(bool isLeft, FootContact surface)
    {
        Foot foot = isLeft ? left : right;
        if ((!foot.Observed && !foot.Landing) || foot.Support.SharesSurface(surface))
            return false;
        foot.Landing = foot.Observed = false;
        foot.LegYaw = 0f;
        foot.Support = surface;
        return true;
    }

    // 在骨架最终写回后采集实际落地的鞋底；记录在支撑面的局部空间以随平台移动。
    internal void RecordPresented(bool isLeft, Vector3 center, Vector3 heading)
    {
        Foot foot = isLeft ? left : right;
        if (!foot.Capture)
            return;
        foot.Capture = false;
        if (Probe.TryContact(center, heading, out FootContact contact) && Mathf.Abs(center.y - contact.Point.y) < 0.065f)
        {
            foot.Support = contact;
            foot.PlantBodyAngle = Vector3.SignedAngle(Vector3.ProjectOnPlane(contact.Forward, Vector3.up),
                motor.transform.forward, Vector3.up);
            foot.LastSupportTwist = 0f;
            if (foot.Replanting || foot.Landing)
                foot.Handover();
            foot.Observed = true;
            foot.Landing = foot.Replanting = false;
        }
    }

    // 离地、停用或行为中断时使此前的支撑和趋向同时失效。
    internal void Clear()
    {
        left.Clear();
        right.Clear();
        Tracking = hasForecast = false;
        plannedLanding = default;
        liftFrame = null;
        turn = idleRelease = 0f;
    }
}
