using System;

// 接管角色下半身，在进入待机时请求播放待机动画。
public class IdleBehavior : BehaviorBase
{
    private readonly AnimationSystem animation;

    // 将待机行为绑定到下半身槽位和本角色的动画系统。
    public IdleBehavior(AnimationSystem animation) : base(BehaviorParts.LowerBody)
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

    // 实际取得下半身控制权时请求播放待机。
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
