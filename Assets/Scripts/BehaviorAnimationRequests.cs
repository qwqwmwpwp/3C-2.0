using System;

// 行为在更新阶段通过自身的入口提交本帧目标，并查询所属层最近一次完成的采样。
public interface IBehaviorAnimation
{
    // 以整段片段和默认过渡提交目标，返回值表示本次请求是否被接收。
    bool TryPlay(string clipName);

    // 按指定起点、区间和过渡提交目标，失败时保留之前的有效请求。
    bool TryPlay(string clipName, AnimationSystem.PlayOptions options);

    // 读取所属层上次已发布的状态，尚无采样时返回失败。
    bool TryGetPlaybackState(out AnimationSystem.PlaybackState state);
}

// 保存一个行为本帧最后一次有效的请求，由实际接管槽位的表现执行。
internal sealed class BehaviorAnimationRequests : AnimationPresentation, IBehaviorAnimation
{
    private AnimationSystem animation;
    private BehaviorParts parts;
    private string pendingName;
    private AnimationSystem.PlayOptions pendingOptions;

    // 从所属行为取得实际部位，将此入口绑定到同一角色的播放层。
    internal void Attach(AnimationSystem animation, BehaviorParts parts)
    {
        if (this.animation != null)
            throw new InvalidOperationException("每个行为需要独立的动画请求入口。");
        this.animation = animation;
        this.parts = parts;
    }

    // 使用完整片段及默认过渡提交播放请求。
    public bool TryPlay(string clipName)
    {
        return TryPlay(clipName, new AnimationSystem.PlayOptions(0f));
    }

    // 校验后替换本行为的目标，首次写入时登记到本帧待清理集合。
    public bool TryPlay(string clipName, AnimationSystem.PlayOptions options)
    {
        if (animation == null || !animation.CanAcceptRequest || !animation.TryResolveClip(clipName, options, out _))
            return false;
        if (pendingName == null)
            animation.TrackPending(this);
        pendingName = clipName;
        pendingOptions = options;
        return true;
    }

    // 查询层快照，即使本行为刚提交了新目标也仍返回上次求值结果。
    public bool TryGetPlaybackState(out AnimationSystem.PlaybackState state)
    {
        state = default;
        return animation != null && animation.TryGetPlaybackState(parts, out state);
    }

    // 只有本帧实际占用槽位的行为会在层更新时消费其目标。
    internal override void Update(AnimationPlaybackLayer layer, float deltaTime)
    {
        if (pendingName != null)
            layer.TryPlayImmediate(pendingName, pendingOptions, out _);
    }

    // 结束本帧，无论请求是否得到槽位都丢弃目标。
    internal void ClearPending()
    {
        pendingName = null;
        pendingOptions = default;
    }
}
