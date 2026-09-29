using UnityEngine;

// The drink inside a held glass or cup: a column scaled up from the bottom by the fill.
public class LiquidLevel : MonoBehaviour
{
    public float depth;

    public void SetFill(float fill)
    {
        fill = Mathf.Clamp01(fill);
        transform.localScale = new Vector3(1f, Mathf.Max(0.0001f, depth * fill), 1f);
        gameObject.SetActive(fill > 0.02f);
    }
}
