using System.Collections;
using UnityEngine;

public class RotateInteractable : Interactable
{
    [SerializeField] private float rotationAmount = 90f;
    [SerializeField] private float rotationDuration = 0.4f;

    private Coroutine rotateRoutine;

    public override void Interact(GameObject interactor)
    {
        if (rotateRoutine != null)
            StopCoroutine(rotateRoutine);
        rotateRoutine = StartCoroutine(RotateBy(rotationAmount, rotationDuration));
    }

    private IEnumerator RotateBy(float amount, float duration)
    {
        Quaternion start = transform.rotation;
        Quaternion end = start * Quaternion.Euler(0f, amount, 0f);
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
