using UnityEngine;
using UnityEngine.InputSystem;

// 组装角色的行为与动画表现，按输入、行为、动画的顺序更新。
[RequireComponent(typeof(GroundMovementMotor), typeof(Animator))]
public class Player : MonoBehaviour
{
    [SerializeField] private GroundMoveSettings groundMoveSettings = new GroundMoveSettings();
    [SerializeField] private LocomotionAnimationSettings locomotionAnimation = new LocomotionAnimationSettings();
    [SerializeField] private AnimationSystem.ClipBinding[] animationClips;
    [SerializeField] private AvatarMask upperBodyMask;
    [SerializeField, Min(0f)] private float upperBodyFadeSeconds = 0.1f;

    private PlayerActions inputActions;
    private BehaviorSystem behaviorSystem;
    private AnimationSystem animationSystem;
    private PlayerCameraOrbit movementCamera;
    private GroundGait gait;
    private MoveBehavior move;
    private IdleBehavior idle;

    public IntentBlackboard IntentBlackboard { get; } = new IntentBlackboard();

    public Vector2 LookDelta { get; private set; } // 本帧的鼠标观察位移，单位为像素。

    // 组装角色行为，给待机绑定请求入口，给移动绑定即时对齐步相的走跑表现。
    private void Awake()
    {
        GroundMovementMotor groundMotor = GetComponent<GroundMovementMotor>();
        inputActions = new PlayerActions();
        var idleRequests = new BehaviorAnimationRequests();
        idle = new IdleBehavior(idleRequests);
        var footRig = GetComponent<FootHeightRigDriver>();
        var probe = footRig != null ? footRig.CreateProbe(groundMotor) : new FootGroundProbe(groundMotor);
        gait = new GroundGait(groundMoveSettings, locomotionAnimation, groundMotor, probe);
        move = new MoveBehavior(IntentBlackboard, groundMotor, groundMoveSettings, gait);
        if (footRig != null)
            footRig.SetGait(gait);
        behaviorSystem = new BehaviorSystem(idle, move);
        animationSystem = new AnimationSystem(GetComponent<Animator>(), animationClips, upperBodyMask, upperBodyFadeSeconds);
        animationSystem.Bind(idle, idleRequests);
        animationSystem.Bind(move, new LocomotionPlayback(move, locomotionAnimation));
    }

    // 启用角色播放图及其脚部约束、启用输入，并选定默认行为。
    private void OnEnable()
    {
        animationSystem.Enable(GetComponent<FootHeightRigDriver>());
        inputActions.Gameplay.Move.performed += ObserveMove;
        inputActions.Gameplay.Move.canceled += ObserveMove;
        inputActions.Gameplay.Enable();
        behaviorSystem.Start();
    }

    // 先采样输入并执行行为，再按已生效的槽位合成本帧姿势。
    private void Update()
    {
        ProcessInputPipeline();
        animationSystem.BeginBehaviorUpdate();
        behaviorSystem.Update();
        var lower = behaviorSystem.Current.Lower;
        if (lower == idle)
            gait.UpdateStanding();
        else if (lower != move && !behaviorSystem.IsScheduled(move))
            move.ForgetInactiveInput();
        animationSystem.Tick(behaviorSystem.Current, Time.deltaTime);
    }

    // 在输入事件发生时保存按下与方向，保留同一渲染帧内已经松开的短按。
    private void ObserveMove(InputAction.CallbackContext context)
    {
        Vector2 value = context.ReadValue<Vector2>();
        IntentBlackboard.ObserveMove(MovementInputProcessor.ToWorld(value, ViewForward));
    }

    private Vector3 ViewForward => movementCamera != null ? movementCamera.ViewForward : Vector3.forward;

    // 用镜头最近提交的朝向采样本帧移动意图，并记录观察输入。
    private void ProcessInputPipeline()
    {
        PlayerActions.GameplayActions gameplay = inputActions.Gameplay;
        LookDelta = gameplay.Look.ReadValue<Vector2>();
        Vector2 held = IntentBlackboard.MovePressed ? gameplay.Move.ReadValue<Vector2>() : Vector2.zero;
        MovementInputProcessor.Process(held, gameplay.Run.IsPressed(), ViewForward, IntentBlackboard);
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
        inputActions.Gameplay.Move.performed -= ObserveMove;
        inputActions.Gameplay.Move.canceled -= ObserveMove;
        inputActions.Gameplay.Disable();
        IntentBlackboard.ObserveMove(Vector3.zero);
        move.DiscardControl();
        behaviorSystem.Stop();
        animationSystem.Disable();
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
