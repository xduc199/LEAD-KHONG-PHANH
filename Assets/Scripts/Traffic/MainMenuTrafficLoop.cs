using UnityEngine;

/// <summary>
/// Decorative, scenery-local traffic for the main menu. Vehicles are pooled once,
/// their gameplay physics/scripts are disabled, and this component drives them with
/// a small menu-only lane AI so the gameplay world-space AI cannot fight the path.
/// </summary>
[DisallowMultipleComponent]
public sealed class MainMenuTrafficLoop : MonoBehaviour
{
    [Header("Scenery Reference")]
    [SerializeField] private Transform sceneryRoot;

    [Header("Vehicle Pool")]
    [SerializeField] private GameObject[] vehiclePrefabs;
    [SerializeField, Min(1)] private int vehicleCount = 4;

    [Header("Road Layout (Scenery Local Space)")]
    [SerializeField] private float[] lanePositions = { -5.5f, 0f, 5.5f };
    [SerializeField] private float roadY = 0f;
    [SerializeField] private float firstSpawnZ = 34f;
    [SerializeField, Min(1f)] private float minSpawnGap = 23f;
    [SerializeField, Min(1f)] private float maxSpawnGap = 30f;
    [SerializeField] private float recycleNearZ = -18f;
    [SerializeField] private float recycleFarZ = 160f;

    [Header("Direction")]
    [SerializeField] private bool travelTowardCamera = true;
    [Tooltip("Turn this off if the vehicle prefab's nose points toward local -Z.")]
    [SerializeField] private bool modelForwardIsPositiveZ = true;

    [Header("Menu Traffic AI")]
    [SerializeField, Range(0f, 1f)] private float laneChangeChance = 0.35f;
    [SerializeField, Min(0.1f)] private float laneDecisionMinDelay = 1.5f;
    [SerializeField, Min(0.1f)] private float laneDecisionMaxDelay = 3.5f;
    [SerializeField, Min(0.1f)] private float laneChangeDuration = 1.1f;
    [SerializeField, Min(0f)] private float laneSafetyDistance = 16f;

    [Header("Traffic Motion")]
    [SerializeField, Min(0f)] private float minSpeed = 9f;
    [SerializeField, Min(0f)] private float maxSpeed = 14f;

    private sealed class VehicleSlot
    {
        public Transform transform;
        public float speed;
        public int laneIndex;
        public int targetLaneIndex;
        public float laneChangeTimer;
        public float laneDecisionTimer;
        public float heightOffset;
        public float laneStartX;
    }

    private VehicleSlot[] slots;
    private Transform poolRoot;

    private float TravelSign => travelTowardCamera ? -1f : 1f;

    private void Awake()
    {
        BuildPool();
    }

    private void Update()
    {
        if (slots == null || lanePositions == null || lanePositions.Length == 0)
            return;

        float delta = Time.unscaledDeltaTime;
        float direction = TravelSign;
        for (int i = 0; i < slots.Length; i++)
        {
            VehicleSlot slot = slots[i];
            if (slot == null || slot.transform == null)
                continue;

            Vector3 position = slot.transform.localPosition;
            position.z += direction * slot.speed * delta;
            slot.transform.localPosition = position;

            TickLaneAI(slot, delta);

            bool passedRecyclePoint = travelTowardCamera
                ? position.z <= recycleNearZ
                : position.z >= recycleFarZ;
            if (passedRecyclePoint)
                Recycle(slot);
        }
    }

    private void BuildPool()
    {
        if (sceneryRoot == null)
        {
            Debug.LogWarning("MainMenuTrafficLoop: assign the Main Menu Scenery root.", this);
            enabled = false;
            return;
        }

        if (vehiclePrefabs == null || vehiclePrefabs.Length == 0)
        {
            Debug.LogWarning("MainMenuTrafficLoop: assign at least one vehicle prefab.", this);
            enabled = false;
            return;
        }

        int validPrefabCount = 0;
        for (int i = 0; i < vehiclePrefabs.Length; i++)
            if (vehiclePrefabs[i] != null)
                validPrefabCount++;

        if (validPrefabCount == 0)
        {
            Debug.LogWarning("MainMenuTrafficLoop: all vehicle prefab references are empty.", this);
            enabled = false;
            return;
        }

        int laneCount = lanePositions == null ? 0 : lanePositions.Length;
        if (laneCount == 0)
        {
            Debug.LogWarning("MainMenuTrafficLoop: add at least one lane position.", this);
            enabled = false;
            return;
        }

        poolRoot = new GameObject("Main Menu Traffic Pool").transform;
        poolRoot.SetParent(sceneryRoot, false);
        poolRoot.gameObject.SetActive(false);

        slots = new VehicleSlot[Mathf.Max(1, vehicleCount)];
        float initialGap = Mathf.Max(1f, minSpawnGap);
        int[] initialLaneUse = new int[laneCount];

        for (int i = 0; i < slots.Length; i++)
        {
            GameObject prefab = GetRandomPrefab();
            if (prefab == null)
                continue;

            int lane = ChooseLeastUsedLane(initialLaneUse, null, -1);
            initialLaneUse[lane]++;

            GameObject vehicle = Instantiate(prefab, poolRoot);
            vehicle.name = $"Menu Traffic {i + 1}";
            vehicle.SetActive(false);
            DisableGameplayComponents(vehicle);

            int orderFromNearSide = travelTowardCamera ? slots.Length - 1 - i : i;
            float z = firstSpawnZ + orderFromNearSide * initialGap;
            vehicle.transform.SetLocalPositionAndRotation(
                new Vector3(lanePositions[lane], roadY, z),
                GetVehicleRotation());
            vehicle.SetActive(true);

            slots[i] = new VehicleSlot
            {
                transform = vehicle.transform,
                speed = Random.Range(Mathf.Min(minSpeed, maxSpeed), Mathf.Max(minSpeed, maxSpeed)),
                laneIndex = lane,
                targetLaneIndex = lane,
                laneDecisionTimer = Random.Range(laneDecisionMinDelay, laneDecisionMaxDelay)
            };
        }

        poolRoot.gameObject.SetActive(true);
        FitPoolToRoad();
    }

    private void FitPoolToRoad()
    {
        float localUpWorldY = sceneryRoot.TransformVector(Vector3.up).y;
        if (Mathf.Abs(localUpWorldY) < 0.0001f)
            return;

        for (int i = 0; i < slots.Length; i++)
        {
            VehicleSlot slot = slots[i];
            if (slot == null || slot.transform == null)
                continue;

            Renderer[] renderers = slot.transform.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
                continue;

            float lowestWorldY = float.PositiveInfinity;
            for (int r = 0; r < renderers.Length; r++)
                if (renderers[r].enabled)
                    lowestWorldY = Mathf.Min(lowestWorldY, renderers[r].bounds.min.y);

            if (float.IsInfinity(lowestWorldY))
                continue;

            Vector3 localPosition = slot.transform.localPosition;
            float roadWorldY = sceneryRoot.TransformPoint(
                new Vector3(localPosition.x, roadY, localPosition.z)).y;
            slot.heightOffset = (roadWorldY - lowestWorldY) / localUpWorldY;
            localPosition.y = roadY + slot.heightOffset;
            slot.transform.localPosition = localPosition;
        }
    }

    private void TickLaneAI(VehicleSlot slot, float delta)
    {
        if (lanePositions.Length < 2)
            return;

        Vector3 position = slot.transform.localPosition;
        if (slot.laneChangeTimer > 0f)
        {
            slot.laneChangeTimer -= delta;
            float t = 1f - Mathf.Clamp01(slot.laneChangeTimer / laneChangeDuration);
            float eased = t * t * (3f - 2f * t);
            position.x = Mathf.Lerp(slot.laneStartX, lanePositions[slot.targetLaneIndex], eased);
            slot.transform.localPosition = position;

            if (slot.laneChangeTimer <= 0f)
            {
                slot.laneIndex = slot.targetLaneIndex;
                position.x = lanePositions[slot.laneIndex];
                slot.transform.localPosition = position;
                slot.laneDecisionTimer = Random.Range(laneDecisionMinDelay, laneDecisionMaxDelay);
            }
            return;
        }

        slot.laneDecisionTimer -= delta;
        if (slot.laneDecisionTimer > 0f)
            return;

        slot.laneDecisionTimer = Random.Range(laneDecisionMinDelay, laneDecisionMaxDelay);
        if (Random.value > laneChangeChance)
            return;

        int nextLane = ChooseSafeLane(slot);
        if (nextLane < 0)
            return;

        slot.laneStartX = position.x;
        slot.targetLaneIndex = nextLane;
        slot.laneChangeTimer = laneChangeDuration;
    }

    private int ChooseSafeLane(VehicleSlot slot)
    {
        int chosenLane = -1;
        int ties = 0;
        for (int lane = 0; lane < lanePositions.Length; lane++)
        {
            if (lane == slot.laneIndex || !IsLaneClear(slot, lane))
                continue;

            int occupancy = 0;
            for (int i = 0; i < slots.Length; i++)
            {
                VehicleSlot other = slots[i];
                if (other != null && other != slot &&
                    (other.laneIndex == lane || other.targetLaneIndex == lane))
                    occupancy++;
            }

            if (chosenLane < 0 || occupancy < ties)
            {
                chosenLane = lane;
                ties = occupancy;
            }
            else if (occupancy == ties && Random.Range(0, 2) == 0)
            {
                chosenLane = lane;
            }
        }

        return chosenLane;
    }

    private bool IsLaneClear(VehicleSlot slot, int lane)
    {
        float z = slot.transform.localPosition.z;
        for (int i = 0; i < slots.Length; i++)
        {
            VehicleSlot other = slots[i];
            if (other == null || other == slot || other.transform == null)
                continue;

            if (other.laneIndex != lane && other.targetLaneIndex != lane)
                continue;

            if (Mathf.Abs(other.transform.localPosition.z - z) < laneSafetyDistance)
                return false;
        }

        return true;
    }

    private void Recycle(VehicleSlot slot)
    {
        float recycleZ = travelTowardCamera ? firstSpawnZ : recycleFarZ;
        for (int i = 0; i < slots.Length; i++)
        {
            VehicleSlot other = slots[i];
            if (other == null || other == slot || other.transform == null)
                continue;

            float otherZ = other.transform.localPosition.z;
            recycleZ = travelTowardCamera
                ? Mathf.Max(recycleZ, otherZ)
                : Mathf.Min(recycleZ, otherZ);
        }

        int lane = ChooseLeastUsedLane(null, slot, slot.laneIndex);
        float gap = Random.Range(Mathf.Min(minSpawnGap, maxSpawnGap), Mathf.Max(minSpawnGap, maxSpawnGap));
        float newZ = travelTowardCamera ? recycleZ + gap : recycleZ - gap;

        slot.transform.SetLocalPositionAndRotation(
            new Vector3(lanePositions[lane], roadY + slot.heightOffset, newZ),
            GetVehicleRotation());
        slot.laneIndex = lane;
        slot.targetLaneIndex = lane;
        slot.laneStartX = lanePositions[lane];
        slot.laneChangeTimer = 0f;
        slot.laneDecisionTimer = Random.Range(laneDecisionMinDelay, laneDecisionMaxDelay);
        slot.speed = Random.Range(Mathf.Min(minSpeed, maxSpeed), Mathf.Max(minSpeed, maxSpeed));
    }

    private int ChooseLeastUsedLane(int[] useCounts, VehicleSlot excludedSlot, int excludeLane)
    {
        int chosenLane = 0;
        int bestCount = int.MaxValue;
        int ties = 0;
        for (int lane = 0; lane < lanePositions.Length; lane++)
        {
            if (lane == excludeLane && lanePositions.Length > 1)
                continue;

            int occupancy = useCounts != null ? useCounts[lane] : 0;
            if (useCounts == null)
            {
                for (int i = 0; i < slots.Length; i++)
                {
                    VehicleSlot other = slots[i];
                    if (other != null && other != excludedSlot &&
                        (other.laneIndex == lane || other.targetLaneIndex == lane))
                        occupancy++;
                }
            }

            if (occupancy < bestCount)
            {
                chosenLane = lane;
                bestCount = occupancy;
                ties = 1;
            }
            else if (occupancy == bestCount)
            {
                ties++;
                if (Random.Range(0, ties) == 0)
                    chosenLane = lane;
            }
        }

        return chosenLane;
    }

    private Quaternion GetVehicleRotation()
    {
        bool shouldRotate180 = travelTowardCamera == modelForwardIsPositiveZ;
        return Quaternion.Euler(0f, shouldRotate180 ? 180f : 0f, 0f);
    }

    private GameObject GetRandomPrefab()
    {
        int start = Random.Range(0, vehiclePrefabs.Length);
        for (int i = 0; i < vehiclePrefabs.Length; i++)
        {
            GameObject candidate = vehiclePrefabs[(start + i) % vehiclePrefabs.Length];
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    private static void DisableGameplayComponents(GameObject vehicle)
    {
        MonoBehaviour[] behaviours = vehicle.GetComponentsInChildren<MonoBehaviour>(true);
        for (int i = 0; i < behaviours.Length; i++)
            behaviours[i].enabled = false;

        Collider[] colliders = vehicle.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            colliders[i].enabled = false;

        Rigidbody[] bodies = vehicle.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < bodies.Length; i++)
        {
            bodies[i].isKinematic = true;
            bodies[i].detectCollisions = false;
        }
    }

    private void OnValidate()
    {
        vehicleCount = Mathf.Max(1, vehicleCount);
        minSpawnGap = Mathf.Max(1f, minSpawnGap);
        maxSpawnGap = Mathf.Max(minSpawnGap, maxSpawnGap);
        minSpeed = Mathf.Max(0f, minSpeed);
        maxSpeed = Mathf.Max(minSpeed, maxSpeed);
        laneChangeDuration = Mathf.Max(0.1f, laneChangeDuration);
        laneDecisionMaxDelay = Mathf.Max(laneDecisionMinDelay, laneDecisionMaxDelay);
        recycleFarZ = Mathf.Max(firstSpawnZ + minSpawnGap, recycleFarZ);
    }
}
