using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// The company's name on the bus - both sides and the back - from the host's profile
// (PlayerProfile.Company), the same on every peer. Before a game (behind the title screen) it
// shows this machine's own company.
public class BusLivery : NetworkBehaviour
{
    [SerializeField] private TextMesh[] letters = new TextMesh[0];

    private readonly NetworkVariable<FixedString64Bytes> company = new NetworkVariable<FixedString64Bytes>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private void Start()
    {
        // Painted on: one-sided and on the body (not seen from inside or through the bus).
        foreach (TextMesh text in letters)
        {
            if (text != null && text.TryGetComponent(out MeshRenderer renderer))
                renderer.sharedMaterial = UiTheme.PaintTextMaterial;
        }
        Paint(PlayerProfile.Company);
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
            company.Value = new FixedString64Bytes(PlayerProfile.Company);
        company.OnValueChanged += (_, value) => Paint(value.ToString());
        Paint(company.Value.ToString());
    }

    private void Paint(string name)
    {
        if (string.IsNullOrEmpty(name))
            return;
        string upper = name.ToUpper(new System.Globalization.CultureInfo("tr-TR"));
        foreach (TextMesh text in letters)
        {
            if (text != null)
                text.text = upper;
        }
    }
}
