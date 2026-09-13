using Unity.Netcode;
using UnityEngine;

public class ColorToggleInteractable : Interactable
{
    [SerializeField] private Color colorA = Color.white;
    [SerializeField] private Color colorB = Color.red;

    private readonly NetworkVariable<bool> isColorB = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private Renderer targetRenderer;

    private void Awake()
    {
        targetRenderer = GetComponent<Renderer>();
    }

    public override void OnNetworkSpawn()
    {
        isColorB.OnValueChanged += HandleColorChanged;
        ApplyColor(isColorB.Value);
    }

    public override void OnNetworkDespawn()
    {
        isColorB.OnValueChanged -= HandleColorChanged;
    }

    public override void Interact(GameObject interactor)
    {
        ToggleServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void ToggleServerRpc()
    {
        isColorB.Value = !isColorB.Value;
    }

    private void HandleColorChanged(bool previous, bool current)
    {
        ApplyColor(current);
    }

    private void ApplyColor(bool useColorB)
    {
        if (targetRenderer != null)
            targetRenderer.material.color = useColorB ? colorB : colorA;
    }
}
