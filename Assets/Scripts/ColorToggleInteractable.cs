using UnityEngine;

public class ColorToggleInteractable : Interactable
{
    [SerializeField] private Color colorA = Color.white;
    [SerializeField] private Color colorB = Color.red;

    private Renderer targetRenderer;
    private bool isColorB;

    private void Awake()
    {
        targetRenderer = GetComponent<Renderer>();
    }

    public override void Interact(GameObject interactor)
    {
        isColorB = !isColorB;
        if (targetRenderer != null)
            targetRenderer.material.color = isColorB ? colorB : colorA;
    }
}
