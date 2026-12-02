using UnityEngine;

// 观测地面接触，在刚体上施加待执行的速度变化与旋转。
[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
[DefaultExecutionOrder(100)]
public sealed class GroundMovementMotor : MonoBehaviour
{
    private const float MaxSupportSeparationSpeed = 0.1f; // 沿接触法线离开地面的速度容差，单位为米/秒。

    [SerializeField, Range(0f, 89f)] private float maxWalkableSlope = 45f;

    private Rigidbody body;
    private CapsuleCollider capsule;
    private Collider groundCollider;
    private Vector3 groundNormal;
    private Vector3 groundTangentVelocity;
    private double contactStep = double.NegativeInfinity;
    private double lastFixedStep = double.NegativeInfinity;

    private Vector3? pendingVelocityChange; // 有值表示行为已提交过本次控制，即使增量恰好为零。
    private Quaternion? pendingRotation;

    public Vector3 PendingVelocityChange => pendingVelocityChange.GetValueOrDefault();
    public Quaternion CurrentOrPendingRotation => pendingRotation ?? body.rotation;
    public bool HasAppliedGroundMotion { get; private set; }
    public float MinWalkableNormalY => Mathf.Cos(maxWalkableSlope * Mathf.Deg2Rad); // 移动接触与脚下探测共用的地面法线下限。

    // 缓存接收地面运动和提供接触的组件。
    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        capsule = GetComponent<CapsuleCollider>();
    }

    // 唤醒原地停用的刚体，使下一次解算恢复地面接触事件。
    private void OnEnable()
    {
        body.WakeUp();
    }

    // 停用时使已有支撑和待提交请求失效。
    private void OnDisable()
    {
        groundCollider = null;
        EndGroundControl();
    }

    // 提供最近一次物理解算中可行走支撑的法线和相对地面切向速度。
    public bool TryGetGround(out Vector3 groundNormal, out Vector3 tangentVelocity)
    {
        bool hasGround = HasGround();
        groundNormal = hasGround ? this.groundNormal : Vector3.up;
        tangentVelocity = hasGround && !body.IsSleeping() ? groundTangentVelocity : Vector3.zero;
        return hasGround;
    }

    // 累加行为本帧产生的世界空间速度变化，单位为米/秒。
    public void AddGroundVelocityChange(Vector3 deltaVelocity)
    {
        pendingVelocityChange = PendingVelocityChange + deltaVelocity;
    }

    // 保存行为本帧算出的刚体目标姿态。
    public void SetPendingRotation(Quaternion rotation)
    {
        pendingRotation = rotation;
    }

    // 丢弃尚未施加的地面速度变化与旋转，保留已经取得的刚体速度。
    public void ClearPendingGroundMotion()
    {
        pendingVelocityChange = null;
        pendingRotation = null;
    }

    // 结束本次地面控制，使下次接管从尚未执行需求的状态开始。
    public void EndGroundControl()
    {
        ClearPendingGroundMotion();
        HasAppliedGroundMotion = false;
    }

    // 一次消费帧间累积的地面控制，并按物理时间补偿支撑面上的切向重力。
    private void FixedUpdate()
    {
        bool hasGround = HasGround();
        lastFixedStep = Time.fixedTimeAsDouble;
        if (!hasGround)
        {
            groundCollider = null;
            EndGroundControl();
            return;
        }

        bool hasMotion = pendingVelocityChange.HasValue || pendingRotation.HasValue;
        if (!hasMotion && body.IsSleeping())
            return;

        Vector3 velocityChange = Vector3.ProjectOnPlane(PendingVelocityChange, groundNormal);
        Quaternion? rotation = pendingRotation;
        ClearPendingGroundMotion();
        if (hasMotion)
            HasAppliedGroundMotion = true;

        if (rotation.HasValue)
            body.MoveRotation(rotation.Value);
        if (body.useGravity)
            velocityChange -= Vector3.ProjectOnPlane(Physics.gravity, groundNormal) * Time.fixedDeltaTime;
        if (velocityChange.sqrMagnitude > 0f)
            body.AddForce(velocityChange, ForceMode.VelocityChange);
    }

    // 判断最近的接触是否仍可作为地面支撑，休眠时物理系统会停止发送持续接触事件。
    private bool HasGround()
    {
        return isActiveAndEnabled && groundCollider != null && !body.isKinematic
            && capsule.enabled && !capsule.isTrigger && groundCollider.enabled
            && groundCollider.gameObject.activeInHierarchy && !groundCollider.isTrigger
            && (contactStep == lastFixedStep || body.IsSleeping());
    }

    // 记录该次物理解算新出现的可行走支撑。
    private void OnCollisionEnter(Collision collision)
    {
        RecordGroundContact(collision);
    }

    // 更新该次物理解算持续存在的可行走支撑。
    private void OnCollisionStay(Collision collision)
    {
        RecordGroundContact(collision);
    }

    // 清除已失去且本步未重新观测到的支撑。
    private void OnCollisionExit(Collision collision)
    {
        if (groundCollider == collision.collider && contactStep != lastFixedStep)
        {
            groundCollider = null;
        }
    }

    // 从本步胶囊的有效接触中选出最向上的法线，记录角色相对支撑点的切向速度。
    private void RecordGroundContact(Collision collision)
    {
        if (!isActiveAndEnabled)
        {
            return;
        }

        float minNormalY = MinWalkableNormalY;
        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            Collider surface = contact.otherCollider;
            if (contact.thisCollider != capsule || surface == null || surface.isTrigger
                || contact.normal.y < minNormalY
                || (groundCollider != null && contactStep == lastFixedStep && contact.normal.y <= groundNormal.y))
            {
                continue;
            }

            Rigidbody groundBody = surface.attachedRigidbody;
            if (groundBody == body)
            {
                continue;
            }

            Vector3 groundVelocity = groundBody != null ? groundBody.GetPointVelocity(contact.point) : Vector3.zero;
            Vector3 relativeVelocity = body.velocity - groundVelocity;
            if (Vector3.Dot(relativeVelocity, contact.normal) > MaxSupportSeparationSpeed)
            {
                continue;
            }

            groundCollider = surface;
            groundNormal = contact.normal;
            groundTangentVelocity = Vector3.ProjectOnPlane(relativeVelocity, groundNormal);
            contactStep = lastFixedStep;
        }
    }
}
