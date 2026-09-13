using UnityEngine;

public class LightToggleInteractable : Interactable
{
    [SerializeField] private Light targetLight;

    private void Awake()
    {
        if (targetLight == null)
            targetLight = GetComponentInChildren<Light>();
    }

    public override void Interact(GameObject interactor)
    {
        if (targetLight != null)
            targetLight.enabled = !targetLight.enabled;
    }
}
