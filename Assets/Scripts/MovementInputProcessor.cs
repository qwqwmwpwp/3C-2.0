using UnityEngine;

// 将角色的二维输入转换为相机相对的世界水平移动意图。
public static class MovementInputProcessor
{
    // 将二维移动限幅到单位圆，并把本帧移动与跑步请求写入黑板。
    public static void Process(Vector2 move, bool runRequested, Vector3 viewForward, IntentBlackboard blackboard)
    {
        Vector2 moveIntent = Vector2.ClampMagnitude(move, 1f);
        blackboard.MoveIntent = moveIntent;
        blackboard.WorldMoveIntent = ToWorld(moveIntent, viewForward);
        blackboard.RunRequested = runRequested;
    }

    // 将方向按同一镜头基底变换到世界空间，供事件与逐帧采样共用。
    internal static Vector3 ToWorld(Vector2 moveIntent, Vector3 viewForward)
    {
        Vector3 forward = Vector3.ProjectOnPlane(viewForward, Vector3.up).normalized;
        if (forward == Vector3.zero)
            forward = Vector3.forward;

        Vector3 right = Vector3.Cross(Vector3.up, forward);
        return right * moveIntent.x + forward * moveIntent.y;
    }
}
