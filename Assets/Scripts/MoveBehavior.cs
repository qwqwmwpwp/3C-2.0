using System;
using UnityEngine;

// 接管下半身地面移动，根据实际物理反馈控制步态、面向和收步。
public sealed class MoveBehavior : BehaviorBase
{
    private const float IntentEpsilonSquared = 0.00000001f;
    private const float VelocityEpsilon = 0.0001f; // 米/秒。

    private readonly IMoveIntent intent;
    private readonly GroundMovementMotor motor;
    private readonly GroundMoveSettings settings;
    private readonly GroundGait gait;
    private readonly LocomotionPlayback locomotion;

    private bool braking;
    private double? settledSince; // 首次观测到制动实速低于停速阈值的游戏时间。

    private bool HasSettled => settledSince.HasValue && Time.timeAsDouble - settledSince.Value >= settings.SettleSeconds
        && motor.PendingVelocityChange.sqrMagnitude <= VelocityEpsilon * VelocityEpsilon;

    // 绑定本角色的移动意图、电机及按素材标定调速的走跑表现。
    public MoveBehavior(IMoveIntent intent, GroundMovementMotor motor, GroundMoveSettings settings,
        AnimationSystem animation, LocomotionAnimationSettings animationSettings = null)
        : base(BehaviorParts.LowerBody)
    {
        this.intent = intent ?? throw new ArgumentNullException(nameof(intent));
        this.motor = motor != null ? motor : throw new ArgumentNullException(nameof(motor));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        locomotion = new LocomotionPlayback(animation, animationSettings);
        gait = new GroundGait(settings);
    }

    // 有移动意图时申请接管下半身。
    public override bool CanEnter()
    {
        return intent.WorldMoveIntent.sqrMagnitude > IntentEpsilonSquared;
    }

    // 允许正式打断，无意图时在未驱动或完成收步后自行退出。
    public override bool CanExit(BehaviorExitRequest request)
    {
        return request.IsInterruption || (!CanEnter() && (!motor.HasAppliedGroundMotion || HasSettled));
    }

    // 从新的地面移动周期开始本次行为。
    protected override void OnStart()
    {
        ResetGroundMovement();
    }

    // 用地面实速推进步态和动画节奏，再按预测速度计算本帧移动控制。
    public override void Update()
    {
        if (!motor.TryGetGround(out Vector3 groundNormal, out Vector3 tangentVelocity))
        {
            ResetGroundMovement(holdPose: true);
            return;
        }

        Vector3 worldIntent = intent.WorldMoveIntent;
        Vector3 desiredDirection = Vector3.ProjectOnPlane(worldIntent, groundNormal).normalized;
        bool hasIntent = worldIntent.sqrMagnitude > IntentEpsilonSquared && desiredDirection != Vector3.zero;
        if (!hasIntent && !motor.HasAppliedGroundMotion)
        {
            ResetGroundMovement(holdPose: true);
            return;
        }

        // 松键时撤回尚未施加的驱动和转向，从实际速度开始制动。
        if (!hasIntent && !braking)
            motor.ClearPendingGroundMotion();
        braking = !hasIntent;

        float frameDuration = Time.deltaTime;
        float actualSpeed = tangentVelocity.magnitude;
        if (!motor.HasAppliedGroundMotion)
            gait.Reset();
        double startStep = gait.StepPosition;
        gait.Observe(actualSpeed, motor.HasAppliedGroundMotion ? frameDuration : 0f);

        float stopSpeed = Mathf.Max(VelocityEpsilon, settings.StopSpeed);
        // 句柄读到上一次采样的位置，用本步起点算倍率；本帧动画在行为更新后才推进。
        locomotion.Update(gait.IsRunning, actualSpeed >= stopSpeed, startStep,
            motor.HasAppliedGroundMotion ? gait.StepsPerSecond : 0f, frameDuration);

        if (braking && actualSpeed < stopSpeed)
        {
            // 末次制动已执行且持续停稳时，交给帧末退出判断，避免反复提交接触残速。
            if (HasSettled)
                return;
            settledSince ??= Time.timeAsDouble;
        }
        else
            settledSince = null;

        // 计算控制时计入本角色尚未执行的增量，计距和停稳判断仍只使用实速。
        Vector3 current = tangentVelocity + Vector3.ProjectOnPlane(motor.PendingVelocityChange, groundNormal);
        float speed = current.magnitude;
        if (braking && speed < stopSpeed)
        {
            motor.AddGroundVelocityChange(-current);
            return;
        }

        float maxSpeed = intent.RunRequested ? settings.RunSpeed : settings.WalkSpeed;
        Vector3 desiredVelocity = hasIntent
            ? desiredDirection * (Mathf.Max(0f, maxSpeed) * Mathf.Clamp01(worldIntent.magnitude))
            : Vector3.zero;
        bool hasTravelDirection = speed >= stopSpeed;
        Vector3 reference = hasTravelDirection ? current / speed : desiredDirection;
        float signedTurn = hasIntent && hasTravelDirection
            ? Vector3.Dot(groundNormal, Vector3.Cross(reference, desiredDirection))
            : 0f;

        Vector3 velocityChange = CalculateVelocityChange(current, desiredVelocity, reference,
            gait.GetPhaseWeight() * frameDuration, gait.GetLateralWeight(signedTurn));
        motor.AddGroundVelocityChange(velocityChange);
        UpdateFacing(reference, frameDuration);
    }

    // 撤销待执行控制并重置步态，保留刚体交给下一行为的实际速度。
    public override void End()
    {
        ResetGroundMovement();
    }

    // 从待执行朝向或当前刚体朝向继续转过本帧允许的角度。
    private void UpdateFacing(Vector3 direction, float frameDuration)
    {
        direction.y = 0f;
        float maxDegrees = Mathf.Max(0f, settings.TurnDegreesPerSecond) * frameDuration;
        if (direction.sqrMagnitude < 0.000001f || maxDegrees <= 0f)
            return;

        Quaternion target = Quaternion.LookRotation(direction, Vector3.up);
        motor.SetPendingRotation(Quaternion.RotateTowards(motor.CurrentOrPendingRotation, target, maxDegrees));
    }

    // 按本帧发力限制纵向和侧向的联合修正，折返时先消除原纵向速度。
    private Vector3 CalculateVelocityChange(Vector3 current, Vector3 target, Vector3 forward, float weightedTime,
        float lateralWeight)
    {
        float currentLongitudinal = Vector3.Dot(current, forward);
        Vector3 error = target - current;
        float longitudinalError = Vector3.Dot(error, forward);
        Vector3 lateralError = error - forward * longitudinalError;

        float targetLongitudinal = currentLongitudinal + longitudinalError;
        if (Mathf.Abs(currentLongitudinal) > VelocityEpsilon && currentLongitudinal * targetLongitudinal < 0f)
            longitudinalError = -currentLongitudinal;

        float longitudinalAcceleration = currentLongitudinal * longitudinalError < 0f
            ? settings.BrakingAcceleration
            : settings.DriveAcceleration;
        float longitudinalLoad = longitudinalError / Mathf.Max(0.01f, longitudinalAcceleration);
        float lateralAcceleration = Mathf.Max(0.01f, settings.LateralAcceleration) * lateralWeight;
        float requiredTime = Mathf.Sqrt(longitudinalLoad * longitudinalLoad +
                                        lateralError.sqrMagnitude / (lateralAcceleration * lateralAcceleration));
        float scale = requiredTime > weightedTime ? weightedTime / requiredTime : 1f;
        return (forward * longitudinalError + lateralError) * scale;
    }

    // 释放物理控制及调速句柄；失去着地驱动时保持最后采样的姿势。
    private void ResetGroundMovement(bool holdPose = false)
    {
        motor.EndGroundControl();
        braking = false;
        locomotion.Reset(holdPose);
        settledSince = null;
        gait.Reset();
    }
}
