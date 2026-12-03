using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Playback = AnimationSystem.Playback;
using PlayOptions = AnimationSystem.PlayOptions;

// 管理一个身体层的行为表现、片段实例和层内过渡。
internal sealed class AnimationPlaybackLayer
{
    private readonly PlayableGraph graph;
    private readonly AnimationSystem animation;
    private readonly List<Playback> active = new List<Playback>();
    private BehaviorBase behavior;
    private AnimationPresentation presentation;
    private Playback target;
    private float fadeElapsed;
    private float fadeDuration;

    internal AnimationMixerPlayable Mixer { get; }
    internal bool HasClips => target != null;
    internal bool HasCurrentTarget { get; private set; } // 本行为已经成功选片，可显示该层。
    internal AnimationSystem.PlaybackState LastSample { get; private set; }

    // 在角色的共享图内创建本层独立的片段混合器。
    internal AnimationPlaybackLayer(PlayableGraph graph, AnimationSystem animation)
    {
        this.graph = graph;
        this.animation = animation;
        Mixer = AnimationMixerPlayable.Create(graph, 0);
    }

    // 切换已取得该层的行为表现，并在采样前读取其本帧状态。
    internal void UpdateBehavior(BehaviorBase next, IReadOnlyDictionary<BehaviorBase, AnimationPresentation> bindings,
        float deltaTime)
    {
        if (next != behavior)
        {
            presentation?.Exit();
            behavior = next;
            presentation = null;
            HasCurrentTarget = false;
            if (next != null && bindings.TryGetValue(next, out presentation))
                presentation.Enter(this);
        }
        presentation?.Update(this, deltaTime);
    }

    // 选中本层目标，复用匹配的淡出实例或按指定区间和相位新建片段。
    internal bool TryPlayImmediate(string name, PlayOptions options, out Playback playback)
    {
        playback = null;
        if (!animation.TryResolveClip(name, options, out AnimationClip clip))
            return false;

        HasCurrentTarget = true;
        if (!options.Restart)
        {
            if (target != null && target.Matches(name, options))
            {
                playback = target;
                playback.ResumeReleasedSample();
                return true;
            }
            for (int i = active.Count - 1; i >= 0; i--)
                if (active[i].Matches(name, options))
                {
                    playback = active[i];
                    break;
                }
        }

        if (playback == null)
        {
            int port = 0;
            while (port < Mixer.GetInputCount() && Mixer.GetInput(port).IsValid())
                port++;
            if (port == Mixer.GetInputCount())
                Mixer.SetInputCount(port + 1);
            playback = new Playback(graph, Mixer, port, name, clip, options);
            active.Add(playback);
        }

        playback.ResumeReleasedSample();

        // 混合途中再次切换时，从每个片段此刻的贡献开始过渡。
        foreach (Playback instance in active)
            instance.FadeStartWeight = Mixer.GetInputWeight(instance.Port);
        target = playback;
        fadeElapsed = 0f;
        fadeDuration = active.Count == 1 ? 0f : options.FadeSeconds;
        if (fadeDuration == 0f)
            ApplyBlend(1f);
        return true;
    }

    // 推进本层权重和片段区间，供角色播放图在同一时刻采样各层。
    internal void PrepareSample(float deltaTime)
    {
        if (active.Count > 1)
        {
            fadeElapsed += deltaTime;
            ApplyBlend(Mathf.Clamp01(fadeElapsed / fadeDuration));
        }
        presentation?.AfterBlend(this);
        foreach (Playback instance in active)
            instance.PrepareSample(deltaTime);
    }

    // 走跑片段按实际步幅混入静止姿势；返回本层实际能够应用的幅度。
    internal float SetStrideAmplitude(Playback walk, Playback run, float amount)
    {
        if (!animation.TryResolveClip("Idle", new PlayOptions(0f), out AnimationClip idle))
            return 1f;
        walk?.SetStrideAmplitude(graph, Mixer, idle, amount);
        run?.SetStrideAmplitude(graph, Mixer, idle, amount);
        return amount;
    }

    // 从仍在本层混合的实例读取当帧实际权重，失效的旧端口不参与。
    internal float WeightOf(Playback clip) => clip != null && active.Contains(clip) ? Mixer.GetInputWeight(clip.Port) : 0f;

    // 求值完成后恢复片段时钟，并发布目标相位、层内权重和整层覆盖权重。
    internal void FinishSample(float layerWeight)
    {
        foreach (Playback instance in active)
            instance.FinishSample();
        LastSample = target != null && target.TryGetTime(out AnimationSystem.PlaybackTime time)
            ? new AnimationSystem.PlaybackState(target.Name, time, Mixer.GetInputWeight(target.Port), layerWeight)
            : default;
    }

    // 写入层内过渡权重并回收已经淡出的片段。
    private void ApplyBlend(float progress)
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            Playback instance = active[i];
            if (instance != target && (progress >= 1f || instance.FadeStartWeight == 0f))
            {
                instance.Release(graph, Mixer);
                active.RemoveAt(i);
            }
            else
                Mixer.SetInputWeight(instance.Port, Mathf.Lerp(instance.FadeStartWeight, instance == target ? 1f : 0f, progress));
        }
    }

    // 回收该层仍持有的片段，覆盖层完全淡出后也可调用。
    internal void ClearClips()
    {
        foreach (Playback instance in active)
            instance.Release(graph, Mixer);
        active.Clear();
        target = null;
        HasCurrentTarget = false;
    }

    // 角色停用时释放表现的跟踪状态和剩余片段。
    internal void Disable()
    {
        presentation?.Exit();
        presentation = null;
        behavior = null;
        ClearClips();
        LastSample = default;
    }
}
