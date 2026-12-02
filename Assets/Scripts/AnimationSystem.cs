using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;
using UnityEngine.Playables;

// 在同一张播放图中管理角色的基础层混合与脚部高度修正。
public sealed class AnimationSystem
{
    // 把调用方使用的名字绑定到角色的动画片段。
    [Serializable]
    public struct ClipBinding
    {
        public string Name;
        public AnimationClip Clip;
    }

    // 指定起播位置、片段有效区间和本次混合时长，三个位置均为归一化值。
    public readonly struct PlayOptions
    {
        public readonly float StartPhase; // 相对于有效区间。
        public readonly float RangeStart;
        public readonly float RangeEnd;
        public readonly float FadeSeconds;
        public readonly bool Restart;

        // 保存本次请求的起播位置、有效区间与混合时长。
        public PlayOptions(float startPhase, float rangeStart = 0f, float rangeEnd = 1f,
            float fadeSeconds = 0.1f, bool restart = false)
        {
            StartPhase = startPhase;
            RangeStart = rangeStart;
            RangeEnd = rangeEnd;
            FadeSeconds = fadeSeconds;
            Restart = restart;
        }

        internal bool IsValid => StartPhase >= 0f && StartPhase <= 1f
            && RangeStart >= 0f && RangeEnd <= 1f && RangeEnd > RangeStart
            && FadeSeconds >= 0f && !float.IsInfinity(FadeSeconds);
    }

    // 描述上次采样的循环序号、本轮进度以及有效区间在一倍率下的时长。
    public readonly struct PlaybackTime
    {
        public readonly long CompletedLoops;
        public readonly double Phase;
        public readonly double DurationSeconds;

        // 记录一个播放实例已经采样的位置。
        internal PlaybackTime(long completedLoops, double phase, double durationSeconds)
        {
            CompletedLoops = completedLoops;
            Phase = phase;
            DurationSeconds = durationSeconds;
        }
    }

    // 代表一次独立的播放，淡出结束时失效，即使同名片段再次播放也不会复用旧句柄。
    public sealed class Playback
    {
        private AnimationClipPlayable node;
        private readonly bool looping;
        private readonly double rangeStartSeconds;
        private readonly double durationSeconds;
        private long completedLoops;
        private float speed = 1f;
        private bool heldForWrap;

        internal readonly string Name;
        internal readonly PlayOptions Options;
        internal readonly int Port;
        internal float FadeStartWeight;

        // 创建片段节点并连接到混合器，从有效区间中指定的位置开始播放。
        internal Playback(PlayableGraph graph, AnimationMixerPlayable mixer, int port, string name,
            AnimationClip clip, PlayOptions options)
        {
            Name = name;
            Port = port;
            Options = options;
            looping = clip.isLooping;
            rangeStartSeconds = (double)clip.length * options.RangeStart;
            durationSeconds = (double)clip.length * (options.RangeEnd - options.RangeStart);
            node = AnimationClipPlayable.Create(graph, clip);
            node.SetTime(rangeStartSeconds + (looping && options.StartPhase == 1f ? 0f : options.StartPhase) * durationSeconds);
            graph.Connect(node, 0, mixer, port);
            mixer.SetInputWeight(port, 0f);
            node.Play();
        }

        // 读取该实例最近采样的位置，已销毁的实例返回失败。
        public bool TryGetTime(out PlaybackTime time)
        {
            time = default;
            if (!node.IsValid())
                return false;

            double phase = (node.GetTime() - rangeStartSeconds) / durationSeconds;
            time = new PlaybackTime(completedLoops, Math.Max(0d, Math.Min(1d, phase)), durationSeconds);
            return true;
        }

        // 设置本实例的非负播放倍率，零倍率使其保持当前姿势。
        public bool TrySetSpeed(float multiplier)
        {
            if (!node.IsValid() || !(multiplier >= 0f) || float.IsInfinity(multiplier))
                return false;

            speed = multiplier;
            node.SetSpeed(multiplier);
            return true;
        }

        // 相同名字和有效区间可以共享当前实例，显式重起时由调用方申请新实例。
        internal bool Matches(string name, PlayOptions options)
        {
            return Name == name && Options.RangeStart == options.RangeStart && Options.RangeEnd == options.RangeEnd;
        }

        // 普通帧由节点按自身倍率推进，跨越有效区间终点时先定位到本帧应采样的位置。
        internal void PrepareSample(float deltaTime)
        {
            double next = node.GetTime() - rangeStartSeconds + deltaTime * (double)speed;
            if (next < durationSeconds || speed == 0f)
                return;

            if (looping)
            {
                long loops = (long)Math.Floor(next / durationSeconds);
                completedLoops += loops;
                next %= durationSeconds;
            }
            else
                next = durationSeconds;

            node.SetTime(rangeStartSeconds + next);
            node.SetSpeed(0d); // 即将求值的这一步已经计入 next。
            heldForWrap = true;
        }

        // 区间边界的姿势已采样，恢复节点的独立时钟。
        internal void FinishSample()
        {
            if (!heldForWrap)
                return;

            node.SetSpeed(speed);
            heldForWrap = false;
        }

        // 释放节点并立即使所有持有该实例的调用方失去访问权。
        internal void Release(PlayableGraph graph, AnimationMixerPlayable mixer)
        {
            mixer.DisconnectInput(Port);
            graph.DestroyPlayable(node);
            node = default;
        }
    }

    private readonly Animator animator;
    private readonly Dictionary<string, AnimationClip> clips = new Dictionary<string, AnimationClip>(StringComparer.Ordinal);
    private readonly List<Playback> active = new List<Playback>();
    private PlayableGraph graph;
    private AnimationMixerPlayable mixer;
    private AnimationPlayableOutput output;
    private FootRigPoseOutput footPoseOutput;
    private Playback target;
    private RuntimeAnimatorController displacedController;
    private float fadeElapsed;
    private float fadeDuration;
    private FootHeightRigDriver feet;
    private RigBuilder rigBuilder;

    // 注册角色播放表；尚未迁移播放表的角色可从原控制器取得同名片段。
    public AnimationSystem(Animator animator, ClipBinding[] bindings = null)
    {
        this.animator = animator != null ? animator : throw new ArgumentNullException(nameof(animator));
        if (bindings != null && bindings.Length > 0)
        {
            foreach (ClipBinding binding in bindings)
            {
                if (binding.Clip == null || string.IsNullOrWhiteSpace(binding.Name))
                    continue;
                if (!clips.TryAdd(binding.Name, binding.Clip))
                    Debug.LogError($"角色播放表中重复的动画名：{binding.Name}", animator);
            }
        }
        else if (animator.runtimeAnimatorController != null)
        {
            foreach (AnimationClip clip in animator.runtimeAnimatorController.animationClips)
                if (clip != null)
                    clips[clip.name] = clip;
        }
    }

    // 建立角色的手动播放图，并将可选的脚部约束接在基础动画输出之后。
    internal void Enable(FootHeightRigDriver footRig)
    {
        if (graph.IsValid())
            return;

        displacedController = animator.runtimeAnimatorController;
        if (displacedController != null)
            animator.runtimeAnimatorController = null;
        graph = PlayableGraph.Create(animator.name + " Animation");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        mixer = AnimationMixerPlayable.Create(graph, 0);
        output = AnimationPlayableOutput.Create(graph, "Character", animator);
        output.SetSourcePlayable(mixer);
        if (footRig != null)
        {
            rigBuilder = footRig.BindToGraph(graph, mixer, out footPoseOutput);
            if (rigBuilder != null)
                feet = footRig;
        }
        graph.Play();
    }

    // 以整段片段和默认倍率按名播放；对当前目标的重复请求保留进度。
    public bool TryPlay(string name)
    {
        return TryPlay(name, new PlayOptions(0f), out _);
    }

    // 按名播放并返回实例句柄；相同名字和区间的淡出实例可从当前权重反向切回。
    public bool TryPlay(string name, PlayOptions options, out Playback playback)
    {
        playback = null;
        if (!graph.IsValid() || !animator || !animator.isActiveAndEnabled || !options.IsValid
            || string.IsNullOrWhiteSpace(name) || !clips.TryGetValue(name, out AnimationClip clip)
            || !clip || clip.length <= 0f)
            return false;

        if (!options.Restart)
        {
            if (target != null && target.Matches(name, options))
            {
                playback = target;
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
            while (port < mixer.GetInputCount() && mixer.GetInput(port).IsValid())
                port++;
            if (port == mixer.GetInputCount())
                mixer.SetInputCount(port + 1);
            playback = new Playback(graph, mixer, port, name, clip, options);
            active.Add(playback);
        }

        // 中途打断混合时保留每个输入的当前贡献，第三个动作也可连续接管。
        foreach (Playback instance in active)
            instance.FadeStartWeight = mixer.GetInputWeight(instance.Port);
        target = playback;
        fadeElapsed = 0f;
        fadeDuration = active.Count == 1 ? 0f : options.FadeSeconds;
        if (fadeDuration == 0f)
            ApplyBlend(1f);
        return true;
    }

    // 每帧推进一次混合和片段时钟，再按脚下地形决定是否修正同一时刻的姿势。
    internal void Tick(float deltaTime)
    {
        if (!graph.IsValid() || target == null || !animator.isActiveAndEnabled)
            return;

        if (active.Count > 1)
        {
            fadeElapsed += deltaTime;
            ApplyBlend(Mathf.Clamp01(fadeElapsed / fadeDuration));
        }
        foreach (Playback instance in active)
            instance.PrepareSample(deltaTime);
        EvaluatePose(deltaTime);
        foreach (Playback instance in active)
            instance.FinishSample();
    }

    // 先输出原动画供脚掌探地，有高差时才在相同播放时间重新求值整张图。
    private void EvaluatePose(float deltaTime)
    {
        // 先让唯一的骨架输出直接采样混合器，读取的脚姿不含上帧约束。
        output.SetSourcePlayable(mixer);
        graph.Evaluate(deltaTime);

        if (feet != null && feet.isActiveAndEnabled && feet.UpdateTargets())
        {
            rigBuilder.SyncLayers();
            output.SetSourcePlayable(footPoseOutput.Node);
            graph.Evaluate(0f);
            feet.QueueSolvedPose(footPoseOutput.Left, footPoseOutput.Right);
        }
    }

    // 从本次混合的起始权重过渡到目标，回收已完全淡出的节点和端口。
    private void ApplyBlend(float progress)
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            Playback instance = active[i];
            if (instance != target && (progress >= 1f || instance.FadeStartWeight == 0f))
            {
                instance.Release(graph, mixer);
                active.RemoveAt(i);
            }
            else
                mixer.SetInputWeight(instance.Port, Mathf.Lerp(instance.FadeStartWeight, instance == target ? 1f : 0f, progress));
        }
    }

    // 停用时先销毁播放图，再释放约束作业并恢复原控制器。
    internal void Disable()
    {
        if (!graph.IsValid())
            return;

        foreach (Playback instance in active)
            instance.Release(graph, mixer);
        active.Clear();
        target = null;
        graph.Destroy();
        graph = default;
        footPoseOutput?.Dispose();
        footPoseOutput = null;
        if (feet != null)
            feet.DiscardSolvedPose();
        if (rigBuilder != null)
            rigBuilder.Clear();
        rigBuilder = null;
        feet = null;
        if (animator && displacedController != null && animator.runtimeAnimatorController == null)
            animator.runtimeAnimatorController = displacedController;
        displacedController = null;
    }
}
