using System;

// 逐帧管理上下半身的行为交接并更新当前运行的行为。
public class BehaviorSystem
{
    private readonly BehaviorBase defaultLowerBodyBehavior;
    private readonly BehaviorBase[] candidates;
    private BehaviorSlots current;
    private BehaviorSlots next;
    private bool isActive;

    // 提供已完成本帧交接的槽位副本，供动画阶段读取实际运行的行为。
    internal BehaviorSlots Current => current;

    // 报告帧末已获准的接管，使一次性输入保留到下一帧的实际进入。
    internal bool IsScheduled(BehaviorBase behavior) => next.Contains(behavior);

    // 接收角色的默认下半身行为和按审批顺序排列的候选行为。
    public BehaviorSystem(BehaviorBase defaultLowerBodyBehavior, params BehaviorBase[] candidates)
    {
        if (defaultLowerBodyBehavior == null)
            throw new ArgumentNullException(nameof(defaultLowerBodyBehavior));
        if (defaultLowerBodyBehavior.Parts != BehaviorParts.LowerBody)
            throw new ArgumentException("默认行为必须只占用下半身。", nameof(defaultLowerBodyBehavior));
        if (candidates == null)
            throw new ArgumentNullException(nameof(candidates));
        if (Array.IndexOf(candidates, null) >= 0)
            throw new ArgumentException("候选行为不能为空。", nameof(candidates));

        this.defaultLowerBodyBehavior = defaultLowerBodyBehavior;
        this.candidates = (BehaviorBase[])candidates.Clone();
    }

    // 角色启用时为首帧申请默认下半身行为。
    public void Start()
    {
        if (isActive)
            return;

        isActive = true;
        TrySchedule(defaultLowerBodyBehavior, ref next);
    }

    // 执行上一帧决定的退出、进入和更新，再形成下一帧的完整组合。
    public void Update()
    {
        if (!isActive)
            return;

        ApplyTransitions();
        current.Upper?.Update();
        current.SeparateLower?.Update();

        if (isActive)
            next = PlanNextFrame();
    }

    // 先退出所有离开的行为，再进入新行为；保留的实例不重复进入。
    private void ApplyTransitions()
    {
        BehaviorSlots exiting = current.Except(next);
        EndIfRunning(exiting.Upper);
        EndIfRunning(exiting.SeparateLower);
        EnterIfNew(next.Upper);
        EnterIfNew(next.SeparateLower);
    }

    // 释放运行实例的全部部位，并执行一次退出。
    private void EndIfRunning(BehaviorBase behavior)
    {
        if (!current.Contains(behavior))
            return;

        current.Release(behavior);
        behavior.End();
    }

    // 让已选定的新实例接管所需部位，并执行一次进入。
    private void EnterIfNew(BehaviorBase behavior)
    {
        if (behavior == null || current.Contains(behavior))
            return;

        current.Assign(behavior);
        behavior.Enter();
    }

    // 先处理自行退出和候选启动，再为仍空缺的下半身申请默认行为。
    private BehaviorSlots PlanNextFrame()
    {
        var planned = current;
        BehaviorExitRequest selfExit = default;
        if (current.Upper?.CanExit(selfExit) == true)
            planned.Release(current.Upper);
        if (current.SeparateLower?.CanExit(selfExit) == true)
            planned.Release(current.SeparateLower);

        BehaviorParts reserved = 0;
        foreach (BehaviorBase candidate in candidates)
        {
            if ((reserved & candidate.Parts) == 0 && TrySchedule(candidate, ref planned))
                reserved |= candidate.Parts;
        }

        if (planned.Lower == null)
            TrySchedule(defaultLowerBodyBehavior, ref planned);

        return planned;
    }

    // 启动条件和所有运行冲突者的打断判断都通过后，才修改待执行组合。
    private bool TrySchedule(BehaviorBase candidate, ref BehaviorSlots planned)
    {
        if (current.Contains(candidate) || !candidate.CanEnter())
            return false;

        // 即使某行为已决定自行退出，它在本帧仍然是运行中的冲突者。
        BehaviorSlots conflicts = current.OccupantsOf(candidate.Parts);
        var interruption = new BehaviorExitRequest(candidate);
        if (conflicts.Upper?.CanExit(interruption) == false ||
            conflicts.SeparateLower?.CanExit(interruption) == false)
            return false;

        planned = planned.Except(conflicts);
        planned.Assign(candidate);
        return true;
    }

    // 角色停用时丢弃待执行组合，并结束所有已进入的行为。
    public void Stop()
    {
        isActive = false;
        next = default;
        ApplyTransitions();
    }
}
