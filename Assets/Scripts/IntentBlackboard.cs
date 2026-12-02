using UnityEngine;

// 保存本角色的当前意图，向移动行为提供只读的移动输入。
public sealed class IntentBlackboard : IMoveIntent
{
    // 输入空间中的移动意图，X 正向表示右，Y 正向表示前。
    public Vector2 MoveIntent { get; internal set; }

    // 世界水平移动意图，向量长度为归一化输入幅度。
    public Vector3 WorldMoveIntent { get; internal set; }

    // 是否按住跑步动作。
    public bool RunRequested { get; internal set; }
}
