using UnityEngine;

// 向行为提供角色最近一次输入采样得到的移动意图和跑步请求。
public interface IMoveIntent
{
    // X 正向表示右，Y 正向表示前，零向量表示无移动意图。
    Vector2 MoveIntent { get; }

    // 世界水平移动意图，向量长度为归一化输入幅度。
    Vector3 WorldMoveIntent { get; }

    // 是否按住跑步动作。
    bool RunRequested { get; }
}

// 提供最近一次有效按下，供跨帧接管的移动行为按序号消费。
internal interface IMovePress
{
    ulong PressSequence { get; }
    Vector3 PressInput { get; } // 保留世界方向与摇杆幅度，供帧间点按施力。
}
