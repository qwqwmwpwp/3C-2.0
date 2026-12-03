using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;
using UnityEngine.Playables;

// 行为更新后驱动各层表现，将全身姿势合成后交给脚部贴地修正。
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

    // 保存最近一次姿势求值后该层目标片段的时间和两级权重。
    public readonly struct PlaybackState
    {
        public readonly string ClipName;
        public readonly long CompletedLoops;
        public readonly double Phase;
        public readonly float ClipWeight; // 目标片段在本层混合器中的权重。
        public readonly float LayerWeight; // 本层在全身姿势中的覆盖权重。

        // 把采样时刻的播放数据复制为行为可保留的只读值。
        internal PlaybackState(string clipName, PlaybackTime time, float clipWeight, float layerWeight)
        {
            ClipName = clipName;
            CompletedLoops = time.CompletedLoops;
            Phase = time.Phase;
            ClipWeight = clipWeight;
            LayerWeight = layerWeight;
        }
    }

    // 代表一次独立的播放，淡出结束时失效，即使同名片段再次播放也不会复用旧句柄。
    public sealed class Playback
    {
        private AnimationClipPlayable node, restPose;
        private AnimationMixerPlayable strideMixer;
        private readonly bool looping;
        private readonly double rangeStartSeconds;
        private readonly double durationSeconds;
        private long completedLoops;
        private float speed = 1f;
        private bool heldForWrap, releasedSample;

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

        // 由地面步态指定本帧采样点，片段在图求值时保持该相位，避免时间重复推进。
        internal void SamplePosition(double position)
        {
            if (!node.IsValid())
                return;
            releasedSample = false;
            completedLoops = looping ? (long)Math.Floor(position) : 0;
            double phase = looping ? position - completedLoops : Math.Max(0d, Math.Min(1d, position));
            node.SetTime(rangeStartSeconds + phase * durationSeconds);
            TrySetSpeed(0f);
        }

        // 把短步的走跑姿势与同角色的站姿混合，缩小整条腿的动作幅度并保留原步相。
        internal void SetStrideAmplitude(PlayableGraph graph, AnimationMixerPlayable parent, AnimationClip idle, float amount)
        {
            if (!node.IsValid() || (!strideMixer.IsValid() && amount >= 1f))
                return;
            if (!strideMixer.IsValid())
            {
                float weight = parent.GetInputWeight(Port);
                parent.DisconnectInput(Port);
                strideMixer = AnimationMixerPlayable.Create(graph, 2);
                restPose = AnimationClipPlayable.Create(graph, idle);
                restPose.SetTime(0d);
                restPose.SetSpeed(0d);
                strideMixer.ConnectInput(0, restPose, 0, 0f);
                strideMixer.ConnectInput(1, node, 0, 1f);
                parent.ConnectInput(Port, strideMixer, 0, weight);
            }
            strideMixer.SetInputWeight(0, 1f - amount);
            strideMixer.SetInputWeight(1, amount);
        }

        // 原表现退出后保持最后的落脚姿势，待下一次选中此实例时恢复普通片段时钟。
        internal void ReleaseSample() => releasedSample = true;

        // 只有从外部步相采样交还的实例需要恢复播放，保留其他调用者设置的倍率。
        internal void ResumeReleasedSample()
        {
            if (releasedSample)
            {
                TrySetSpeed(1f);
                if (strideMixer.IsValid())
                {
                    strideMixer.SetInputWeight(0, 0f);
                    strideMixer.SetInputWeight(1, 1f);
                }
                releasedSample = false;
            }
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
            if (strideMixer.IsValid())
            {
                graph.DestroyPlayable(strideMixer);
                graph.DestroyPlayable(restPose);
            }
            graph.DestroyPlayable(node);
            node = default;
        }
    }

    private readonly Animator animator;
    private readonly Dictionary<string, AnimationClip> clips = new Dictionary<string, AnimationClip>(StringComparer.Ordinal);
    private readonly Dictionary<BehaviorBase, AnimationPresentation> presentations =
        new Dictionary<BehaviorBase, AnimationPresentation>();
    private readonly List<BehaviorAnimationRequests> pendingRequests = new List<BehaviorAnimationRequests>();
    private readonly AvatarMask upperBodyMask;
    private readonly float upperBodyFadeSeconds;
    private PlayableGraph graph;
    private AnimationPlaybackLayer baseLayer;
    private AnimationPlaybackLayer upperLayer;
    private AnimationLayerMixerPlayable bodyMixer;
    private AnimationPlayableOutput output;
    private FootRigPoseOutput footPoseOutput;
    private RuntimeAnimatorController displacedController;
    private FootHeightRigDriver feet;
    private RigBuilder rigBuilder;

    internal bool CanAcceptRequest { get; private set; }

    // 注册角色播放表和上半身覆盖设置，旧角色可从原控制器取得同名片段。
    internal AnimationSystem(Animator animator, ClipBinding[] bindings, AvatarMask upperBodyMask, float upperBodyFadeSeconds)
    {
        this.animator = animator != null ? animator : throw new ArgumentNullException(nameof(animator));
        this.upperBodyMask = upperBodyMask;
        this.upperBodyFadeSeconds = Mathf.Max(0f, upperBodyFadeSeconds);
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

    // 绑定行为的播放来源，外部请求入口按该行为的槽位查询状态。
    internal void Bind(BehaviorBase behavior, AnimationPresentation presentation)
    {
        if (behavior == null)
            throw new ArgumentNullException(nameof(behavior));
        if (behavior.Parts == BehaviorParts.UpperBody && upperBodyMask == null)
            throw new InvalidOperationException("绑定上半身动画表现前，请先为角色指定上半身遮罩。");
        if (presentations.ContainsKey(behavior))
            throw new ArgumentException("行为已经绑定了动画表现。", nameof(behavior));
        if (presentation is BehaviorAnimationRequests requests)
            requests.Attach(this, behavior.Parts);
        presentations.Add(behavior, presentation ?? throw new ArgumentNullException(nameof(presentation)));
    }

    // 提交和执行共用相同的片段、起播区间与过渡参数校验。
    internal bool TryResolveClip(string name, PlayOptions options, out AnimationClip clip)
    {
        clip = null;
        return options.IsValid && !string.IsNullOrWhiteSpace(name) && clips.TryGetValue(name, out clip)
            && clip && clip.length > 0f;
    }

    // 只登记本帧提交过目标的行为，包括本帧交接后已失去槽位的来源。
    internal void TrackPending(BehaviorAnimationRequests requests)
    {
        pendingRequests.Add(requests);
    }

    // 按行为部位读取已发布的快照，全身行为与下半身行为读取基础层。
    internal bool TryGetPlaybackState(BehaviorParts parts, out PlaybackState state)
    {
        AnimationPlaybackLayer layer = parts == BehaviorParts.UpperBody ? upperLayer : baseLayer;
        state = layer != null ? layer.LastSample : default;
        return state.ClipName != null;
    }

    // 释放本帧所有请求，避免未获槽位的目标在以后重新进入时被执行。
    private void ClearPendingRequests()
    {
        foreach (BehaviorAnimationRequests requests in pendingRequests)
            requests.ClearPending();
        pendingRequests.Clear();
    }

    // 开放本轮行为交接和更新的提交窗口，上一轮若中断也不会遗留待播目标。
    internal void BeginBehaviorUpdate()
    {
        if (CanAcceptRequest)
            ClearPendingRequests();
        CanAcceptRequest = graph.IsValid();
    }

    // 建立独立的基础和覆盖层，将同一个分层输出用于正常采样和脚部约束。
    internal void Enable(FootHeightRigDriver footRig)
    {
        if (graph.IsValid())
            return;

        displacedController = animator.runtimeAnimatorController;
        if (displacedController != null)
            animator.runtimeAnimatorController = null;
        graph = PlayableGraph.Create(animator.name + " Animation");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        baseLayer = new AnimationPlaybackLayer(graph, this);
        upperLayer = new AnimationPlaybackLayer(graph, this);
        bodyMixer = AnimationLayerMixerPlayable.Create(graph, 2);
        bodyMixer.ConnectInput(0, baseLayer.Mixer, 0, 1f);
        bodyMixer.ConnectInput(1, upperLayer.Mixer, 0, 0f);
        if (upperBodyMask != null)
            bodyMixer.SetLayerMaskFromAvatarMask(1, upperBodyMask);
        output = AnimationPlayableOutput.Create(graph, "Character", animator);
        output.SetSourcePlayable(bodyMixer);
        if (footRig != null)
        {
            rigBuilder = footRig.BindToGraph(graph, bodyMixer, out footPoseOutput);
            if (rigBuilder != null)
                feet = footRig;
        }
        graph.Play();
    }

    // 消费本帧实际占用者的目标，完成姿势求值后才发布可读状态。
    internal void Tick(BehaviorSlots current, float deltaTime)
    {
        CanAcceptRequest = false;
        if (!graph.IsValid())
            return;

        try
        {
            // 全身行为只在基础层执行一次，上半身原有的覆盖随交接淡出。
            baseLayer.UpdateBehavior(current.Lower, presentations, deltaTime);
            upperLayer.UpdateBehavior(current.Upper == current.Lower ? null : current.Upper, presentations, deltaTime);
            if (!animator.isActiveAndEnabled)
                return;
            UpdateUpperWeight(deltaTime);
            if (!baseLayer.HasClips && !upperLayer.HasClips)
                return;

            baseLayer.PrepareSample(deltaTime);
            upperLayer.PrepareSample(deltaTime);
            EvaluatePose(deltaTime);
            baseLayer.FinishSample(bodyMixer.GetInputWeight(0));
            upperLayer.FinishSample(bodyMixer.GetInputWeight(1));
        }
        finally
        {
            ClearPendingRequests();
        }
    }

    // 从当前覆盖权重向新目标过渡，完全让出上半身后回收旧片段。
    private void UpdateUpperWeight(float deltaTime)
    {
        float targetWeight = upperLayer.HasCurrentTarget ? 1f : 0f;
        float weight = bodyMixer.GetInputWeight(1);
        if (weight != targetWeight)
        {
            weight = upperBodyFadeSeconds > 0f
                ? Mathf.MoveTowards(weight, targetWeight, deltaTime / upperBodyFadeSeconds) : targetWeight;
            bodyMixer.SetInputWeight(1, weight);
        }
        if (targetWeight == 0f && weight == 0f && upperLayer.HasClips)
            upperLayer.ClearClips();
    }

    // 先输出合成姿势供脚掌探地，任一脚需要调整位置或旋转时在同一播放时间求值 Rig。
    private void EvaluatePose(float deltaTime)
    {
        // 两次求值都从同一个分层姿势出发，探地读取的脚姿不含上帧约束。
        if (feet != null && feet.isActiveAndEnabled)
            feet.CalibrateClips(graph, output, bodyMixer, animator, clips);
        output.SetSourcePlayable(bodyMixer);
        graph.Evaluate(deltaTime);

        if (feet != null && feet.isActiveAndEnabled && feet.UpdateTargets(1f - bodyMixer.GetInputWeight(1)))
        {
            rigBuilder.SyncLayers();
            output.SetSourcePlayable(footPoseOutput.Node);
            graph.Evaluate(0f);
            feet.QueueSolvedPose(footPoseOutput.Left, footPoseOutput.Right);
        }
    }

    // 清空请求和层快照，销毁播放图并恢复原控制器。
    internal void Disable()
    {
        CanAcceptRequest = false;
        ClearPendingRequests();
        if (!graph.IsValid())
            return;

        baseLayer.Disable();
        upperLayer.Disable();
        baseLayer = null;
        upperLayer = null;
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
