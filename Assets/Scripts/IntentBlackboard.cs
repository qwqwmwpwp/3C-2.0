using UnityEngine;

// 保存本角色的当前意图，向移动行为提供只读的移动输入。
public sealed class IntentBlackboard : IMoveIntent, IMovePress
{
    public ulong PressSequence { get; private set; }
    public Vector3 PressDirection => pressInput.normalized;
    Vector3 IMovePress.PressInput => pressInput;
    private Vector3 pressInput;
    private bool movePressed;

    // 用不同的进出阈值记录按下沿，持续调整摇杆方向只更新本次方向。
    internal void ObserveMove(Vector3 world)
    {
        float threshold = movePressed ? 0.08f : 0.15f;
        bool active = world.sqrMagnitude >= threshold * threshold;
        if (active)
        {
            if (!movePressed)
                PressSequence++;
            pressInput = Vector3.ClampMagnitude(world, 1f);
        }
        movePressed = active;
    }

    internal bool MovePressed => movePressed;

    // 输入空间中的移动意图，X 正向表示右，Y 正向表示前。
    public Vector2 MoveIntent { get; internal set; }

    // 世界水平移动意图，向量长度为归一化输入幅度。
    public Vector3 WorldMoveIntent { get; internal set; }

    // 是否按住跑步动作。
    public bool RunRequested { get; internal set; }
}
