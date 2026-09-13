using System.Collections;
using Unity.Netcode;
using UnityEngine;

public class RotateInteractable : Interactable
{
    [SerializeField] private float rotationAmount = 90f;
    [SerializeField] private float rotationDuration = 0.4f;

    // Starts at identity, matching every interactable's un-rotated scene placement,
    // so late-joining clients that receive this as their initial value snap correctly.
    private readonly NetworkVariable<Quaternion> targetRotation = new NetworkVariable<Quaternion>(
        Quaternion.identity,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private Coroutine rotateRoutine;

    public override void OnNetworkSpawn()
    {
        transform.rotation = targetRotation.Value;
        targetRotation.OnValueChanged += HandleTargetRotationChanged;
    }

    public override void OnNetworkDespawn()
    {
        targetRotation.OnValueChanged -= HandleTargetRotationChanged;
    }

    public override void Interact(GameObject interactor)
    {
        RotateServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void RotateServerRpc()
    {
        targetRotation.Value = targetRotation.Value * Quaternion.Euler(0f, rotationAmount, 0f);
    }

    private void HandleTargetRotationChanged(Quaternion previous, Quaternion current)
    {
        if (rotateRoutine != null)
            StopCoroutine(rotateRoutine);
        rotateRoutine = StartCoroutine(RotateTo(current, rotationDuration));
    }

    private IEnumerator RotateTo(Quaternion end, float duration)
    {
        Quaternion start = transform.rotation;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            transform.rotation = Quaternion.Slerp(start, end, elapsed / duration);
            yield return null;
        }
        transform.rotation = end;
    }
}
