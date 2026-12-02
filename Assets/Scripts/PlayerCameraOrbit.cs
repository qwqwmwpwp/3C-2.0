using UnityEngine;

// 保持独立于角色朝向的观察角，并将玩家的位置和鼠标输入转换为镜头支点姿态。
public sealed class PlayerCameraOrbit : MonoBehaviour
{
    [SerializeField] private Player player;
    [SerializeField] private float pivotHeight = 1.35f; // 相对角色根节点的世界高度，单位为米。
    [SerializeField, Min(0f)] private float sensitivity = 0.15f; // 每像素对应的旋转角度。

    private float yaw;
    private float pitch = 12f;
    private CursorLockMode previousCursorLock;

    internal Vector3 ViewForward { get; private set; } = Vector3.forward; // 最近提交的世界空间镜头支点前向。

    // 以场景玩家的水平朝向作为初始观察方向。
    private void Awake()
    {
        if (player == null)
            return;

        yaw = player.transform.eulerAngles.y;
        UpdatePivotPose();
    }

    // 锁定鼠标并成为本角色的移动朝向来源。
    private void OnEnable()
    {
        previousCursorLock = Cursor.lockState;
        Cursor.lockState = CursorLockMode.Locked;

        if (player != null)
            player.SetMovementCamera(this);
    }

    // 释放鼠标占用和本镜头提供的移动朝向绑定。
    private void OnDisable()
    {
        Cursor.lockState = previousCursorLock;

        if (player != null)
            player.ClearMovementCamera(this);
    }

    // 在玩家读取输入之后、Cinemachine 更新镜头之前提交本帧的支点姿态。
    private void LateUpdate()
    {
        if (player == null)
            return;

        Vector2 delta = player.LookDelta;
        yaw = Mathf.Repeat(yaw + delta.x * sensitivity, 360f);
        pitch = Mathf.Clamp(pitch - delta.y * sensitivity, -15f, 70f);
        UpdatePivotPose();
    }

    // 提交跟随角色的支点姿态，并发布本次提交的观察前向。
    private void UpdatePivotPose()
    {
        Vector3 position = player.transform.position + Vector3.up * pivotHeight;
        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
        transform.SetPositionAndRotation(position, rotation);
        ViewForward = rotation * Vector3.forward;
    }
}
