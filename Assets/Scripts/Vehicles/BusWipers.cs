using System.Collections.Generic;
using UnityEngine;

// The windscreen wipers: each arm swings up off its park position and back, about its pivot
// (its own origin), while someone's at the wheel and the dash's wiper switch says so - on, or
// automatic while it's raining or snowing (Vehicle.Cabin). Every peer runs them.
[RequireComponent(typeof(Vehicle))]
public class BusWipers : MonoBehaviour
{
    [System.Serializable]
    public class Arm
    {
        public Transform arm;
        public Vector3 axis = Vector3.forward; // arm-local, turning it upward with a positive angle
        [HideInInspector] public Quaternion rest;
    }

    [SerializeField] private Arm[] arms = new Arm[0];
    [SerializeField] private float sweepDegrees = 80f;
    [SerializeField] private float strokeSeconds = 1.3f;
    [SerializeField] private float rainOn = 0.2f;

    private Vehicle vehicle;
    private float phase; // 0..1 per stroke (up and back)
    private bool running;
    private float washWipeUntil;

    private void Awake()
    {
        vehicle = GetComponent<Vehicle>();
        foreach (Arm arm in arms)
        {
            if (arm.arm != null)
                arm.rest = arm.arm.localRotation;
        }
    }

    private void Update()
    {
        WorldEnvironment world = WorldEnvironment.Instance;
        Vehicle.CabinSettings settings = vehicle.Cabin;
        int mode = settings.Wipers;
        bool falling = world != null && (world.Rain > rainOn || world.Snow > rainOn);
        // The washer brings them on for a couple of strokes after it, whatever the switch says.
        if (settings.Washing)
            washWipeUntil = Time.time + strokeSeconds * 2f;
        bool wanted = vehicle.IsOccupied && (mode == 2 || (mode == 1 && falling) || Time.time < washWipeUntil);
        // A stroke always finishes back in the park position.
        if (wanted || phase > 0f)
        {
            phase += Time.deltaTime / strokeSeconds;
            if (phase >= 1f)
                phase = wanted ? phase - 1f : 0f;
        }
        running = wanted;

        float angle = sweepDegrees * (0.5f - 0.5f * Mathf.Cos(phase * Mathf.PI * 2f));
        foreach (Arm arm in arms)
        {
            if (arm.arm != null)
                arm.arm.localRotation = arm.rest * Quaternion.AngleAxis(angle, arm.axis);
        }
    }

    public bool Running => running;

    public IEnumerable<Transform> Arms
    {
        get
        {
            foreach (Arm arm in arms)
                yield return arm.arm;
        }
    }
}
