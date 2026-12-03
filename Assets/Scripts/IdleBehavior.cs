using System;

// 在下半身空闲时接管槽位，进入时提交一次待机播放请求。
public class IdleBehavior : BehaviorBase
{
    private readonly IBehaviorAnimation animation;

    // 将待机绑定到下半身及本行为独立的动画请求入口。
    public IdleBehavior(IBehaviorAnimation animation) : base(BehaviorParts.LowerBody)
    {
        this.animation = animation ?? throw new ArgumentNullException(nameof(animation));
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

    // 取得下半身槽位后提交待机目标，持续待机沿用已经开始的播放。
    protected override void OnStart()
    {
        animation.TryPlay("Idle");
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
