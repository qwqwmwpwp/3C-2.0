using System;
using UnityEngine;

// 保存角色走跑片段的落脚标定，将同一步态映射到各片段的采样位置。
[Serializable]
public sealed class LocomotionAnimationSettings
{
    // 在一个完整左右脚循环内标记两次触地，并限定该循环在导入片段中的有效长度。
    [Serializable]
    public struct ClipCycle
    {
        [SerializeField, Range(0f, 1f)] private float leftContact;  // 左脚落地在有效循环中的比例。
        [SerializeField, Range(0f, 1f)] private float rightContact; // 右脚落地在有效循环中的比例。
        [SerializeField, Range(0f, 1f)] private float cycleEnd;     // 有效循环终点在导入片段中的比例。

        // 以素材的落脚帧、有效周期帧数和导入帧数建立归一化标定。
        internal ClipCycle(int leftFrame, int rightFrame, int cycleFrames, int importedFrames)
        {
            leftContact = (float)leftFrame / cycleFrames;
            rightContact = (float)rightFrame / cycleFrames;
            cycleEnd = (float)cycleFrames / importedFrames;
        }

        public float CycleEnd => cycleEnd;

        // 将物理的累计步数映射成片段的累计周期，保留跨片尾及跨步的落脚序号。
        internal double PositionAtStep(double stepPosition)
        {
            double cycle = Math.Floor(stepPosition * 0.5d);
            double step = stepPosition - cycle * 2d;
            double right = rightContact < leftContact ? rightContact + 1d : rightContact;
            return step < 1d
                ? cycle + leftContact + (right - leftContact) * step
                : cycle + right + (leftContact + 1d - right) * (step - 1d);
        }
    }

    // 从本脚初次触地到踩实、抬跟和离地的时刻，单位为到对侧触地的单步数。
    [Serializable]
    public struct SupportTiming
    {
        public float Flat, Heel, Off;

        // 将源 FBX 的逐帧接触边界换算为物理步相。
        internal SupportTiming(float flat, float heel, float off, float framesPerStep)
        {
            Flat = flat / framesPerStep;
            Heel = heel / framesPerStep;
            Off = off / framesPerStep;
        }
    }

    // Walk 左 9/11/19/24 帧、右 24/25/下一圈 5/9 帧；Run 支撑期短于单步。
    public SupportTiming WalkLeft = new SupportTiming(2, 10, 15, 15);
    public SupportTiming WalkRight = new SupportTiming(1, 11, 15, 15);
    public SupportTiming RunLeft = new SupportTiming(1, 3, 5, 9);
    public SupportTiming RunRight = new SupportTiming(1, 3, 5, 9);

    // 缺少新标定的旧序列化资源使用同一素材的默认支撑区间。
    internal SupportTiming Support(bool left, bool running)
    {
        SupportTiming value = running ? (left ? RunLeft : RunRight) : (left ? WalkLeft : WalkRight);
        if (value.Off <= 0f)
            return running ? new SupportTiming(1, 3, 5, 9) : new SupportTiming(2, 10, 15, 15);
        return value;
    }

    // Erika 走路在第 30 帧完成循环，Unity 导入范围为第 0–34 帧。
    public ClipCycle Walk = new ClipCycle(9, 24, 30, 34);
    public ClipCycle Run = new ClipCycle(6, 15, 18, 18);
}
