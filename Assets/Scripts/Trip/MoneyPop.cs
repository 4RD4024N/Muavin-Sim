using UnityEngine;

// "+250 TL" over someone's head when money is made (a ticket checked, a drink served): it pops
// up, rises and fades, facing the camera, with a coin's chime. Red for money lost.
public class MoneyPop : MonoBehaviour
{
    private const float Seconds = 1.8f;

    private TextMesh text;
    private Color color;
    private float born;
    private Vector3 start;

    public static void Show(Vector3 at, int amount)
    {
        if (amount == 0)
            return;
        GameObject obj = new GameObject("MoneyPop");
        MoneyPop pop = obj.AddComponent<MoneyPop>();
        pop.start = at;
        pop.born = Time.time;
        pop.color = amount > 0 ? new Color(0.45f, 0.95f, 0.45f) : new Color(1f, 0.42f, 0.38f);
        pop.text = obj.AddComponent<TextMesh>();
        pop.text.font = UiTheme.Font;
        pop.text.fontSize = 64;
        pop.text.fontStyle = FontStyle.Bold;
        pop.text.characterSize = 0.022f;
        pop.text.anchor = TextAnchor.LowerCenter;
        pop.text.alignment = TextAlignment.Center;
        pop.text.text = amount > 0 ? $"+{amount} TL" : $"{amount} TL";
        pop.text.color = pop.color;
        obj.GetComponent<MeshRenderer>().sharedMaterial = UiTheme.Text3DMaterial;
        obj.transform.position = at;
        if (amount > 0)
            GameAudio.Coin();
    }

    private void LateUpdate()
    {
        float age = (Time.time - born) / Seconds;
        if (age >= 1f)
        {
            Destroy(gameObject);
            return;
        }
        // Up fast then slowing; a little pop in size at the start; fading over the last half.
        float rise = 1f - (1f - age) * (1f - age);
        transform.position = start + Vector3.up * (0.25f + rise * 0.7f);
        float pop = 1f + Mathf.Sin(Mathf.Clamp01(age * 5f) * Mathf.PI) * 0.35f;
        transform.localScale = Vector3.one * pop;
        Color c = color;
        c.a = age < 0.5f ? 1f : 1f - (age - 0.5f) * 2f;
        text.color = c;
        Camera view = Camera.main;
        if (view != null)
            transform.rotation = Quaternion.LookRotation(transform.position - view.transform.position, Vector3.up);
    }
}
