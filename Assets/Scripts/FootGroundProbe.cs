using System;
using UnityEngine;

// 将鞋底接触位置、法线和鞋尖方向保存在所踩碰撞体的局部空间。
internal readonly struct FootContact
{
    private readonly Collider surface;
    private readonly Vector3 point, normal, forward;

    // 将一次有效命中和脚掌朝向绑定到支撑面。
    internal FootContact(RaycastHit hit, Vector3 heading)
    {
        surface = hit.collider;
        Transform frame = surface.transform;
        point = frame.InverseTransformPoint(hit.point);
        normal = frame.InverseTransformDirection(hit.normal);
        Vector3 tangent = Vector3.ProjectOnPlane(heading, hit.normal).normalized;
        forward = frame.InverseTransformDirection(tangent);
    }

    internal bool Valid => surface != null && surface.enabled && !surface.isTrigger && surface.gameObject.activeInHierarchy;
    // 判断当前鞋底是否仍踩在同一个有效碰撞体上。
    internal bool SharesSurface(FootContact other) => Valid && other.Valid && surface == other.surface;

    internal Vector3 Point => surface.transform.TransformPoint(point);
    internal Vector3 Normal => surface.transform.TransformDirection(normal).normalized;
    internal Vector3 Forward => surface.transform.TransformDirection(forward).normalized;
}

// 对当前物理场景执行逐脚探地，规划和地形 IK 共用坡度、层与鞋底平面。
internal sealed class FootGroundProbe
{
    private readonly GroundMovementMotor motor;
    private readonly float above, below;
    private readonly int mask;
    private RaycastHit[] hits = new RaycastHit[8];
    internal float PlaneOffset { get; }

    // 使用角色既有的可行走坡度和探测范围。
    internal FootGroundProbe(GroundMovementMotor motor, float planeOffset = 0f, float above = 0.25f,
        float below = 0.25f, int mask = Physics.DefaultRaycastLayers)
    {
        this.motor = motor;
        PlaneOffset = planeOffset;
        this.above = above;
        this.below = below;
        this.mask = mask;
    }

    // 在角色支撑坡面上估算鞋底下方的射线高度，返回最近的可行走外部表面。
    internal bool TryContact(Vector3 floor, Vector3 heading, out FootContact contact)
    {
        Vector3 root = motor.transform.position;
        floor.y = root.y + PlaneOffset;
        if (motor.TryGetGround(out Vector3 n, out _) && n.y > 0.01f)
            floor.y -= ((floor.x - root.x) * n.x + (floor.z - root.z) * n.z) / n.y;
        var scene = motor.gameObject.scene.GetPhysicsScene();
        int count;
        Vector3 origin = floor + Vector3.up * above;
        while ((count = scene.Raycast(origin, Vector3.down, hits, above + below, mask,
            QueryTriggerInteraction.Ignore)) == hits.Length)
            Array.Resize(ref hits, hits.Length * 2);

        float nearest = float.PositiveInfinity;
        contact = default;
        float minY = motor.MinWalkableNormalY;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = hits[i];
            if (hit.distance >= nearest || hit.normal.y < minY || hit.collider.transform.IsChildOf(motor.transform))
                continue;
            nearest = hit.distance;
            contact = new FootContact(hit, heading);
        }
        return nearest < float.PositiveInfinity;
    }
}
