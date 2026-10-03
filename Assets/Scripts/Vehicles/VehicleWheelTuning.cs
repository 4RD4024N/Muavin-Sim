using UnityEngine;

// A plain asset (not a scene object) so hand-tuned wheel offsets survive re-running
// PlayerSceneSetup.SetupPlayer - that tool destroys and rebuilds the Bus GameObject (and
// every VehicleWheel on it) from scratch every time it runs, which would silently wipe out
// any adjustment made directly on a scene object's Inspector fields. Living here instead,
// VehicleWheel.Create reads whatever values are saved in this asset each time it builds a
// fresh wheel, so edits made once in the Inspector keep applying across rebuilds.
//
// Physics only - the collider's own rotation (which plane it rolls in, which way it faces)
// and the direction/strength its motor torque actually drives it.
[CreateAssetMenu(fileName = "VehicleWheelTuning", menuName = "Muavin Sim/Vehicle Wheel Tuning")]
public class VehicleWheelTuning : ScriptableObject
{
    [Header("Front (steerable) wheels")]
    [Tooltip("Extra rotation (degrees) applied on top of the calculated collider rotation. Use this to fix the wheel rolling in the wrong plane or the bus driving/steering the wrong way.")]
    [SerializeField] private Vector3 frontColliderEulerOffset;
    [Tooltip("Multiplies this wheel's motor torque. Negative reverses it (fixes a wheel spinning backwards relative to the bus's actual motion); magnitude away from 1 makes this wheel push harder or softer than the others, e.g. 0.5 = half torque, 2 = double.")]
    [SerializeField] private float frontTorqueMultiplier = 1f;

    [Header("Rear (driven, non-steering) wheels")]
    [SerializeField] private Vector3 rearColliderEulerOffset;
    [SerializeField] private float rearTorqueMultiplier = 1f;

    // After changing any field above: run Tools > Set Up Multiplayer Foundation, then
    // Play to see the result - these only apply when a wheel is (re)built, not live.
    public Quaternion GetColliderRotationOffset(bool steerable) =>
        Quaternion.Euler(steerable ? frontColliderEulerOffset : rearColliderEulerOffset);

    public float GetTorqueMultiplier(bool steerable) =>
        steerable ? frontTorqueMultiplier : rearTorqueMultiplier;
}
