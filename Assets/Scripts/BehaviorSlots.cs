// 保存上下半身的行为归属，同一全身行为可占用两个槽位。
internal struct BehaviorSlots
{
    public BehaviorBase Upper { get; private set; }
    public BehaviorBase Lower { get; private set; }
    public BehaviorBase SeparateLower => Lower != Upper ? Lower : null;

    // 查询组合中是否有指定的行为实例。
    public bool Contains(BehaviorBase behavior)
    {
        return behavior != null && (Upper == behavior || Lower == behavior);
    }

    // 找出当前占用请求部位的行为，供调度器逐个询问。
    public BehaviorSlots OccupantsOf(BehaviorParts parts)
    {
        return new BehaviorSlots
        {
            Upper = (parts & BehaviorParts.UpperBody) != 0 ? Upper : null,
            Lower = (parts & BehaviorParts.LowerBody) != 0 ? Lower : null
        };
    }

    // 找出本组合中存在、另一组合中没有的行为实例。
    public BehaviorSlots Except(BehaviorSlots other)
    {
        return new BehaviorSlots
        {
            Upper = other.Contains(Upper) ? null : Upper,
            Lower = other.Contains(Lower) ? null : Lower
        };
    }

    // 将已获准的行为放入它需要的全部槽位。
    public void Assign(BehaviorBase behavior)
    {
        if ((behavior.Parts & BehaviorParts.UpperBody) != 0)
            Upper = behavior;
        if ((behavior.Parts & BehaviorParts.LowerBody) != 0)
            Lower = behavior;
    }

    // 释放该行为占用的全部槽位。
    public void Release(BehaviorBase behavior)
    {
        if (Upper == behavior)
            Upper = null;
        if (Lower == behavior)
            Lower = null;
    }
}
