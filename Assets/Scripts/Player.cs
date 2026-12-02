using UnityEngine;

// 组装角色的输入、行为和动画，并逐帧采样意图、调度行为。
[RequireComponent(typeof(GroundMovementMotor), typeof(Animator))]
public class Player : MonoBehaviour
{
    [SerializeField] private GroundMoveSettings groundMoveSettings = new GroundMoveSettings();
    [SerializeField] private LocomotionAnimationSettings locomotionAnimation = new LocomotionAnimationSettings();
    [SerializeField] private AnimationSystem.ClipBinding[] animationClips;

    private PlayerActions inputActions;
    private BehaviorSystem behaviorSystem;
    private PlayerCameraOrbit movementCamera;

    public IntentBlackboard IntentBlackboard { get; } = new IntentBlackboard();
    public AnimationSystem Animation { get; private set; }

    public Vector2 LookDelta { get; private set; } // 本帧的鼠标观察位移，单位为像素。

    // 创建本角色的输入、动画和行为系统，将动画需求入口交给待机与移动行为。
    private void Awake()
    {
        GroundMovementMotor groundMotor = GetComponent<GroundMovementMotor>();
        inputActions = new PlayerActions();
        Animation = new AnimationSystem(GetComponent<Animator>(), animationClips);
        behaviorSystem = new BehaviorSystem(
            defaultLowerBodyBehavior: new IdleBehavior(Animation),
            candidates: new BehaviorBase[] { new MoveBehavior(IntentBlackboard, groundMotor, groundMoveSettings,
                Animation, locomotionAnimation) });
    }

    // 启用角色播放图及其脚部约束、启用输入，并选定默认行为。
    private void OnEnable()
    {
        Animation.Enable(GetComponent<FootHeightRigDriver>());
        inputActions.Gameplay.Enable();
        behaviorSystem.Start();
    }

    // 先采样输入和更新行为，再统一求值本帧的动画请求和倍率。
    private void Update()
    {
        ProcessInputPipeline();
        behaviorSystem.Update();
        Animation.Tick(Time.deltaTime);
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

    // 结束角色行为、释放播放图并清除已停用的移动输入。
    private void OnDisable()
    {
        inputActions.Gameplay.Disable();
        behaviorSystem.Stop();
        Animation.Disable();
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
