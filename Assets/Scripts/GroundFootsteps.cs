using UnityEngine;

// 本帧叠加在原动画鞋底上的偏移、偏航及独立的地形滚脚权重。
internal struct GroundFootPose
{
    internal Vector3 Offset;
    internal float Yaw, LegYaw, TiltWeight, Roll;
}

// 维护每只脚的摆动姿态和踩实后的地面接触。
internal sealed class GroundFootsteps
{
    private const float SwingResponseSeconds = 0.05f;
    private const float StrideGain = 0.45f;
    private const float SideGain = 0.35f;
    private const float YawGain = 0.3f;
    private const float PlantHeightTolerance = 0.065f; // 沿用角色原有的踩实高度容差，单位为米。

    // 保存行为可用的地面支撑和跨摆动、承重交接的连续偏移。
    private sealed class Foot
    {
        internal FootContact Support;
        internal bool Observed, Capture, Replanting;
        internal Vector3 Entry, Applied; // 角色局部水平轴，单位为世界米。
        internal float EntryYaw, AppliedYaw, PlantBodyAngle;
        internal float Roll, LegYaw, EntryRoll, LastSupportTwist, ReplantPhase;
        internal Vector3 SwingVelocity, SwingOffset; // 相对原动画的局部水平速度和本步新增位移。
        internal float SwingYawRate, SwingYaw; // 附加偏航速度（度/秒）及本步累计角度。

        // 新的摆动单独积分，上一阶段的可见姿态由 Entry 渐退。
        internal void ResetSwing()
        {
            SwingVelocity = SwingOffset = Vector3.zero;
            SwingYawRate = SwingYaw = 0f;
        }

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
            Observed = Capture = Replanting = false;
            Roll = LegYaw = EntryRoll = LastSupportTwist = ReplantPhase = 0f;
            Entry = Applied = Vector3.zero;
            EntryYaw = AppliedYaw = 0f;
            ResetSwing();
        }
    }

    private readonly GroundMovementMotor motor;
    private readonly GroundMoveSettings settings;
    internal readonly FootGroundProbe Probe;
    private readonly Foot left = new Foot(), right = new Foot();
    private bool swingLeft, nextLeft = true;
    private float idleRelease;
    internal bool Tracking { get; private set; }
    private bool HasSupport => left.Support.Valid || right.Support.Valid;

    // 绑定角色脚下的物理场景和匹配上限。
    internal GroundFootsteps(GroundMovementMotor motor, GroundMoveSettings settings, FootGroundProbe probe)
    {
        this.motor = motor;
        this.settings = settings;
        Probe = probe;
    }

    // 开始观测站姿，传送后丢弃远处的足印；尚未采到接触时保留待交接的姿态。
    internal void Stand()
    {
        if (HasSupport && !NearBody(left.Support) && !NearBody(right.Support))
            Clear();
        Tracking = true;
    }

    // 校验原支撑仍位于角色附近，传送和地面销毁后重新建脚位。
    private bool NearBody(FootContact foot) => foot.Valid && (foot.Point - motor.transform.position).sqrMagnitude < 1.44f;

    // 先考虑当前站姿的支撑和目标方向，再决定第一只摆动脚。
    internal bool ChooseLeft(Vector3 direction)
    {
        FootContact leftBase = left.Support, rightBase = right.Support;
        if (!HasSupport)
        {
            // 首次着地可按站姿选脚，这两个试探点不写入承重足印。
            Transform root = motor.transform;
            float width = Mathf.Max(0.03f, settings.StanceHalfWidth);
            Probe.TryContact(root.position + root.rotation * new Vector3(-width, 0f, 0.24f), root.forward, out leftBase);
            Probe.TryContact(root.position + root.rotation * new Vector3(width, 0f, -0.24f), root.forward, out rightBase);
        }
        if (!leftBase.Valid || !rightBase.Valid)
            return !leftBase.Valid;
        float side = Vector3.Dot(direction, motor.transform.right);
        if (Mathf.Abs(side) > 0.45f)
            return side < 0f;
        float front = Vector3.Dot(leftBase.Point - rightBase.Point, direction);
        return Mathf.Abs(front) > 0.04f ? front < 0f : nextLeft;
    }

    // 抬脚时释放上一处支撑，承接离地前实际显示的姿势。
    internal void Begin(bool leftSwings)
    {
        swingLeft = leftSwings;
        nextLeft = !leftSwings;
        Foot swing = swingLeft ? left : right;
        swing.Handover();
        swing.ResetSwing();
        swing.Support = default;
        swing.Observed = swing.Replanting = false;
        idleRelease = 0f;
    }

    // 每个运动子步只积分一次附加速度，保留本步末段已经形成的脚位和鞋尖方向。
    internal void AdvanceSwing(Vector3 velocityError, float turnRate, float startPhase, float endPhase, float dt)
    {
        Foot foot = swingLeft ? left : right;
        Vector3 target = new Vector3(velocityError.x * SideGain, 0f, velocityError.z * StrideGain);
        float yawLimit = Mathf.Max(0f, settings.TurnFootYaw);
        float maxRate = yawLimit / (2f * SwingResponseSeconds);
        float targetRate = Mathf.Clamp(turnRate * YawGain, -maxRate, maxRate);
        float response = 1f - Mathf.Exp(-dt / SwingResponseSeconds);
        // 用指数平滑在本段内的速度积分，抬脚和临近触地时连续降低新增修正。
        float weight = Mathf.Sin(Mathf.PI * (startPhase + endPhase) * 0.5f);
        weight *= weight;
        float memoryTime = SwingResponseSeconds * response;
        Vector3 travel = target * dt + (foot.SwingVelocity - target) * memoryTime;
        float yaw = targetRate * dt + (foot.SwingYawRate - targetRate) * memoryTime;
        foot.SwingVelocity = Vector3.Lerp(foot.SwingVelocity, target, response);
        foot.SwingYawRate = Mathf.Lerp(foot.SwingYawRate, targetRate, response);

        // 转速达到 180 度/秒或横移达到 1 米/秒时，使用完整的转弯修正范围。
        float corner = Mathf.Clamp01(Mathf.Max(Mathf.Abs(turnRate) / 180f, Mathf.Abs(velocityError.x)));
        float straightCap = Mathf.Max(0f, settings.StraightFootBias);
        float cap = Mathf.Lerp(straightCap, Mathf.Max(straightCap, settings.TurnFootBias), corner);
        // 转弯结束后只限制新增加的偏移，避免缩回已经迈出的脚。
        foot.SwingOffset = Vector3.ClampMagnitude(foot.SwingOffset + travel * weight, Mathf.Max(cap, foot.SwingOffset.magnitude));
        foot.SwingYaw = Mathf.Clamp(foot.SwingYaw + yaw * weight, -yawLimit, yawLimit);
        float carry = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.4f, endPhase));
        foot.Applied = foot.Entry * carry + foot.SwingOffset;
        foot.AppliedYaw = foot.EntryYaw * carry + foot.SwingYaw;
    }

    // 步相跨过触地时继承上一帧摆动修正，等鞋底踩实后再记录实际的支撑参考。
    internal void Land(bool oldFootUnloads)
    {
        left.Handover();
        right.Handover();
        Foot foot = swingLeft ? left : right;
        foot.Support = default;
        foot.Observed = false;
        Foot oldSupport = swingLeft ? right : left;
        if ((oldFootUnloads || oldSupport.Roll > 0f) && oldSupport.Support.Valid)
        {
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
        LocomotionAnimationSettings.SupportTiming timing, float runWeight, float dt)
    {
        Foot foot = isLeft ? left : right;
        bool swing = moving && isLeft == swingLeft;
        // 小腿每帧释放上次扭转；只有仍承重时新发生的相对转动才会继续扯动它。
        GroundFootPose pose = new GroundFootPose { TiltWeight = 1f, LegYaw = foot.LegYaw * Mathf.Exp(-dt / 0.09f) };
        if (swing)
            ApplySwing(foot, phase, runWeight, ref pose);
        else if (foot.Replanting)
            SettleUnloadedFoot(foot, dt, ref pose);
        else
            ApplySupport(foot, center, heading, moving, phase, timing, runWeight, ref pose);
        if (swing || !foot.Observed)
        {
            // 附加横摆最多到角色中线，素材本身的交叉姿势仍然可以呈现。
            float side = isLeft ? -1f : 1f;
            float soleSide = side * Vector3.Dot(center - motor.transform.position, motor.transform.right);
            foot.Applied.x = side * Mathf.Max(side * foot.Applied.x, -Mathf.Max(0f, soleSide));
        }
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

    // 在摆动姿势上设置滚脚和贴坡权重，动画求值只读取已推进的水平位姿。
    private static void ApplySwing(Foot foot, float phase, float runWeight, ref GroundFootPose pose)
    {
        float lift = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.4f, phase));
        float approach = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.55f, 1f, phase));
        pose.TiltWeight = lift * (1f - runWeight) + approach;
        pose.Roll = foot.EntryRoll * lift;
        foot.Capture = false;
    }

    // 踩实时仅抵消超出容差的滑动，抬跟或身体扭转时逐步卸去影响。
    private void ApplySupport(Foot foot, Vector3 center, Vector3 heading, bool moving, float phase,
        LocomotionAnimationSettings.SupportTiming timing, float runWeight, ref GroundFootPose pose)
    {
        if (foot.Observed && !foot.Support.Valid)
            foot.Clear();
        pose.Roll = moving ? Mathf.InverseLerp(timing.Heel, timing.Off, phase) : 0f;
        float release = moving ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(timing.Flat, timing.Off, phase)) : idleRelease;
        float carry = foot.Observed ? 1f - release : 1f;
        foot.Applied = foot.Entry * carry;
        foot.AppliedYaw = foot.EntryYaw * carry;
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
            float turnWeight = Mathf.InverseLerp(3f, 25f, Mathf.Abs(twist));
            float supportReach = Mathf.Lerp(settings.StraightFootBias, settings.StandingReach, turnWeight);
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
        if (!foot.Observed || foot.Support.SharesSurface(surface))
            return false;
        foot.Clear();
        return true;
    }

    // 在骨架最终写回后采集实际落地的鞋底；记录在支撑面的局部空间以随平台移动。
    internal void RecordPresented(bool isLeft, Vector3 center, Vector3 heading)
    {
        Foot foot = isLeft ? left : right;
        if (!foot.Capture)
            return;
        foot.Capture = false;
        if (Probe.TryContact(center, heading, out FootContact contact) && Mathf.Abs(center.y - contact.Point.y) <= PlantHeightTolerance)
        {
            foot.Support = contact;
            foot.PlantBodyAngle = Vector3.SignedAngle(Vector3.ProjectOnPlane(contact.Forward, Vector3.up),
                motor.transform.forward, Vector3.up);
            foot.LastSupportTwist = 0f;
            foot.Handover();
            foot.Observed = true;
            foot.Replanting = false;
        }
    }

    // 离地、停用或行为中断时使此前的支撑和趋向同时失效。
    internal void Clear()
    {
        left.Clear();
        right.Clear();
        Tracking = false;
        idleRelease = 0f;
    }
}
