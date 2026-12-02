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
    [Min(0.01f)] public float WalkStepLength = 0.78f;
    [Min(0.01f)] public float RunStepLength = 1.55f;

    [Header("地面加速度（米/秒²）")]
    [Min(0.01f)] public float DriveAcceleration = 7f;
    [Min(0.01f)] public float BrakingAcceleration = 9f;
    [Min(0.01f)] public float LateralAcceleration = 8f;

    [Header("转向与收步")]
    [Min(0f)] public float TurnDegreesPerSecond = 540f;
    [Min(0.001f)] public float StopSpeed = 0.08f; // 米/秒，同时作为可靠行进方向的下限。
    [Min(0f)] public float SettleSeconds = 0.08f;
}
