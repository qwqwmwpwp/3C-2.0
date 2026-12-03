using System;
using UnityEngine;

// 保存角色在 Inspector 中可调的地面移动与步态参数。
[Serializable]
public sealed class GroundMoveSettings
{
    [Header("移速与步态速度（米/秒）")]
    [Min(0.01f)] public float WalkSpeed = 1.6f;
    [Min(0.01f)] public float RunSpeed = 4.5f;
    [Min(0f)] public float RunEnterSpeed = 2.3f;
    [Min(0f)] public float RunExitSpeed = 2f;

    [Header("单步距离（米）")]
    [Min(0.01f)] public float StartStepLength = 0.30f;
    [Min(0.01f)] public float WalkStepLength = 0.84f; // 源走路循环 30 帧约前进 1.68 米。
    [Min(0.01f)] public float RunStepLength = 1.55f;

    [Header("脚部趋向匹配")]
    [Min(0f)] public float StraightFootBias = 0.025f; // 平地直走的水平修正上限，米。
    [Min(0f)] public float TurnFootBias = 0.07f;      // 明显转向时水平修正上限，米。
    [Range(0f, 30f)] public float TurnFootYaw = 12f; // 转向附加的鞋尖偏航上限，度。

    [Header("地面加速度（米/秒²）")]
    [Min(0.01f)] public float DriveAcceleration = 7f;
    [Min(0.01f)] public float BrakingAcceleration = 9f;
    [Min(0.01f)] public float LateralAcceleration = 8f;
    [Range(0f, 0.3f)] public float RunTurnSpeedLoss = 0.30f; // 满幅跑步掉头时，目标速率相对直跑的最大降幅。

    [Header("点按与换步")]
    [Min(0.01f)] public float TapDistance = 0.12f; // 点按时身体沿地面前进的距离。
    [Min(0.05f)] public float ShortStepSeconds = 0.30f;
    [Min(0.02f)] public float StanceHalfWidth = 0.10f;
    [Min(0.05f)] public float StandingReach = 0.38f; // 可保持的单脚水平偏移。
    [Range(10f, 120f)] public float PivotAngle = 45f;

    [Header("转向与收步")]
    [Min(0f)] public float TurnDegreesPerSecond = 1800f; // 持续输入时的峰值角速度，度/秒。
    [Range(1f, 90f)] public float MaxBodyLeadAngle = 30f; // 高速时身体目标可领先当前行进方向的最大角度。
    [Range(1f, 120f)] public float TurnPerStep = 50f; // 单脚承重的可扭转角度，也是点按余转的单步上限。
    [Min(1f)] public float TurnAcceleration = 18000f; // 对称起转和制动，默认各用 0.1 秒转过 90 度。
    [Range(0f, 35f)] public float ShinTwist = 12f; // 承重小腿绕长轴的附加角度上限。
    [Min(0.001f)] public float StopSpeed = 0.08f; // 米/秒，同时作为可靠行进方向的下限。
    [Min(0f)] public float SettleSeconds = 0.08f;
}
