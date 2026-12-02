// 表示只接管角色下半身的待机行为。
public class IdleBehavior : BehaviorBase
{
    // 将待机行为绑定到下半身槽位。
    public IdleBehavior() : base(BehaviorParts.LowerBody)
    {
    }

    // 调度器请求下半身补位时允许进入待机。
    public override bool CanEnter()
    {
        return true;
    }

    // 持续待机，直到其他行为申请接管下半身。
    public override bool CanExit(BehaviorExitRequest request)
    {
        return request.IsInterruption;
    }

    // 开始待机行为。
    protected override void OnStart()
    {
    }

    // 推进当前帧的待机行为。
    public override void Update()
    {
    }

    // 结束待机行为。
    public override void End()
    {
    }
}
