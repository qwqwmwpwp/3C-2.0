// 由动画层在行为交接和持续运行时调用，具体表现只控制传入的播放层。
internal abstract class AnimationPresentation
{
    // 本行为接管动画层时初始化播放。
    internal virtual void Enter(AnimationPlaybackLayer layer) { }

    // 在本帧采样前把行为结果应用到该层的播放实例。
    internal virtual void Update(AnimationPlaybackLayer layer, float deltaTime) { }

    // 层内过渡权重提交后，允许依赖混合姿势的表现同步本帧约束。
    internal virtual void AfterBlend(AnimationPlaybackLayer layer) { }

    // 行为让出动画层时释放表现侧的跟踪，淡出实例仍由该层管理。
    internal virtual void Exit() { }
}
