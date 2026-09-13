using Unity.Netcode;
using UnityEngine;

public class LightToggleInteractable : Interactable
{
    [SerializeField] private Light targetLight;

    private readonly NetworkVariable<bool> isOn = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private void Awake()
    {
        if (targetLight == null)
            targetLight = GetComponentInChildren<Light>();
    }

    public override void OnNetworkSpawn()
    {
        isOn.OnValueChanged += HandleIsOnChanged;
        ApplyState(isOn.Value);
    }

    public override void OnNetworkDespawn()
    {
        isOn.OnValueChanged -= HandleIsOnChanged;
    }

    public override void Interact(GameObject interactor)
    {
        ToggleServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void ToggleServerRpc()
    {
        isOn.Value = !isOn.Value;
    }

    private void HandleIsOnChanged(bool previous, bool current)
    {
        ApplyState(current);
    }

    private void ApplyState(bool on)
    {
        if (targetLight != null)
            targetLight.enabled = on;
    }
}
