using UnityEngine;

// 持有角色输入和地面移动设置，逐帧采样意图并调度行为。
[RequireComponent(typeof(GroundMovementMotor))]
public class Player : MonoBehaviour
{
    [SerializeField] private GroundMoveSettings groundMoveSettings = new GroundMoveSettings();

    private PlayerActions inputActions;
    private BehaviorSystem behaviorSystem;
    private PlayerCameraOrbit movementCamera;

    public IntentBlackboard IntentBlackboard { get; } = new IntentBlackboard();

    public Vector2 LookDelta { get; private set; } // 本帧的鼠标观察位移，单位为像素。

    // 获取角色组件并创建该角色独立使用的输入动作和行为系统。
    private void Awake()
    {
        GroundMovementMotor groundMotor = GetComponent<GroundMovementMotor>();
        inputActions = new PlayerActions();
        behaviorSystem = new BehaviorSystem(
            defaultLowerBodyBehavior: new IdleBehavior(),
            candidates: new BehaviorBase[] { new MoveBehavior(IntentBlackboard, groundMotor, groundMoveSettings) });
    }

    // 启用玩法输入并为首帧选定默认行为。
    private void OnEnable()
    {
        inputActions.Gameplay.Enable();
        behaviorSystem.Start();
    }

    // 先刷新本角色的输入意图，再推进本帧行为调度。
    private void Update()
    {
        ProcessInputPipeline();
        behaviorSystem.Update();
    }

    // 用镜头最近提交的朝向采样本帧移动意图，并记录观察输入。
    private void ProcessInputPipeline()
    {
        PlayerActions.GameplayActions gameplay = inputActions.Gameplay;
        LookDelta = gameplay.Look.ReadValue<Vector2>();
        Vector3 viewForward = movementCamera != null ? movementCamera.ViewForward : Vector3.forward;
        MovementInputProcessor.Process(
            gameplay.Move.ReadValue<Vector2>(), gameplay.Run.IsPressed(), viewForward, IntentBlackboard);
    }

    // 使用已绑定到本角色的环绕镜头来解释方向输入。
    internal void SetMovementCamera(PlayerCameraOrbit cameraOrbit)
    {
        movementCamera = cameraOrbit;
    }

    // 解除当前镜头的绑定，使移动输入回退到固定世界轴。
    internal void ClearMovementCamera(PlayerCameraOrbit cameraOrbit)
    {
        if (movementCamera == cameraOrbit)
            movementCamera = null;
    }

    // 结束角色行为并清除已停用的移动输入。
    private void OnDisable()
    {
        inputActions.Gameplay.Disable();
        behaviorSystem.Stop();
        IntentBlackboard.MoveIntent = Vector2.zero;
        IntentBlackboard.WorldMoveIntent = Vector3.zero;
        IntentBlackboard.RunRequested = false;
        LookDelta = Vector2.zero;
    }

    // 释放该角色持有的输入动作资源。
    private void OnDestroy()
    {
        inputActions.Dispose();
    }
}
