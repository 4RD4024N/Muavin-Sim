using UnityEngine;

// The items of one kind standing on the galley counter: the first CounterCount children of
// 'items' show, the rest are hidden - three waters, one handed out, two left standing.
public class CounterShelf : MonoBehaviour
{
    [SerializeField] private DrinkType drink;
    [SerializeField] private Transform items;

    private void LateUpdate()
    {
        RefreshmentStock stock = RefreshmentStock.Instance;
        if (items == null || stock == null || !stock.IsSpawned || !stock.Tracks(drink))
            return;
        int shown = stock.CounterCount(drink);
        for (int i = 0; i < items.childCount; i++)
        {
            GameObject item = items.GetChild(i).gameObject;
            bool visible = i < shown;
            if (item.activeSelf != visible)
                item.SetActive(visible);
        }
    }
}
