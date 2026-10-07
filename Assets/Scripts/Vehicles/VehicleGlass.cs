using Unity.Netcode;
using UnityEngine;

// The windscreen's grime, cell by cell over the glass (WindscreenRain's plane: right x up),
// kept by the server and seen alike by everyone: road dust, bugs and spray build up all over
// it (WindscreenFilm works out how fast); the washer with the wipers only gets the swept area
// clean, and not entirely; the rest - the top, the edges, what's dried on - comes off with a
// soapy brush by hand (the rest stops' wash kit, PlayerController).
public partial class Vehicle
{
    public const int GlassColumns = 16, GlassRows = 10;

    private readonly NetworkList<byte> glassDirt = new NetworkList<byte>();
    private float[] glassDirtServer;
    private float glassFlushAt;

    public NetworkList<byte> GlassDirtList => glassDirt;
    public bool HasGlassCells => glassDirt != null && glassDirt.Count == GlassColumns * GlassRows;

    public float GlassDirtCell(int column, int row) => HasGlassCells ? glassDirt[row * GlassColumns + column] / 255f : 0f;

    // How dirty the glass is overall (0-1).
    public float GlassDirtAverage
    {
        get
        {
            if (!HasGlassCells)
                return 0f;
            int sum = 0;
            for (int i = 0; i < glassDirt.Count; i++)
                sum += glassDirt[i];
            return sum / (255f * glassDirt.Count);
        }
    }

    private bool ServerGlassReady()
    {
        if (!IsServer || !IsSpawned)
            return false;
        if (glassDirtServer == null)
        {
            glassDirtServer = new float[GlassColumns * GlassRows];
            if (glassDirt.Count == glassDirtServer.Length)
            {
                for (int i = 0; i < glassDirtServer.Length; i++)
                    glassDirtServer[i] = glassDirt[i] / 255f;
            }
            else
            {
                glassDirt.Clear();
                for (int i = 0; i < glassDirtServer.Length; i++)
                    glassDirt.Add(0);
            }
        }
        return true;
    }

    // Server: grime settling all over the glass.
    public void ServerSoilGlass(float amount)
    {
        if (!ServerGlassReady() || amount <= 0f)
            return;
        for (int i = 0; i < glassDirtServer.Length; i++)
            glassDirtServer[i] = Mathf.Min(1f, glassDirtServer[i] + amount);
        ServerFlushGlass(false);
    }

    // Server: the washer and the wipers - the swept area (the lower middle of the glass) down
    // towards 'floor' (what's dried on stays); the top band and the corners not at all.
    public void ServerWashGlass(float amount, float floor)
    {
        if (!ServerGlassReady() || amount <= 0f)
            return;
        for (int row = 0; row < GlassRows; row++)
        {
            for (int column = 0; column < GlassColumns; column++)
            {
                if (!InWiperSweep(column, row))
                    continue;
                int i = row * GlassColumns + column;
                if (glassDirtServer[i] > floor)
                    glassDirtServer[i] = Mathf.Max(floor, glassDirtServer[i] - amount);
            }
        }
        ServerFlushGlass(false);
    }

    // The wipers' fan: the lower three quarters, short of the outer columns' upper half.
    private static bool InWiperSweep(int column, int row)
    {
        if (row >= GlassRows * 3 / 4)
            return false;
        bool outer = column < 2 || column >= GlassColumns - 2;
        return !(outer && row >= GlassRows / 3);
    }

    // Server: a soapy brush over the glass at 'at' (on the plane: along right, along up, meters)
    // - each cell within 'radius' cleaner by up to 'amount', less towards the edge of the brush.
    // How much it took off, all told.
    public float ServerScrubGlass(Vector2 at, Vector2 halfSize, float radius, float amount)
    {
        if (!ServerGlassReady())
            return 0f;
        float cellW = halfSize.x * 2f / GlassColumns, cellH = halfSize.y * 2f / GlassRows;
        float removed = 0f;
        for (int row = 0; row < GlassRows; row++)
        {
            for (int column = 0; column < GlassColumns; column++)
            {
                Vector2 middle = new Vector2(-halfSize.x + (column + 0.5f) * cellW, -halfSize.y + (row + 0.5f) * cellH);
                float distance = Vector2.Distance(middle, at);
                if (distance > radius)
                    continue;
                int i = row * GlassColumns + column;
                float take = Mathf.Min(glassDirtServer[i], amount * Mathf.Lerp(1f, 0.35f, distance / radius));
                glassDirtServer[i] -= take;
                removed += take;
            }
        }
        ServerFlushGlass(true);
        return removed;
    }

    // The cells that changed by a step out to everyone (a few times a second, at once while scrubbing).
    private void ServerFlushGlass(bool now)
    {
        if (!now && Time.time < glassFlushAt)
            return;
        glassFlushAt = Time.time + 0.5f;
        for (int i = 0; i < glassDirtServer.Length && i < glassDirt.Count; i++)
        {
            byte value = (byte)Mathf.Clamp(Mathf.RoundToInt(glassDirtServer[i] * 255f), 0, 255);
            if (glassDirt[i] != value)
                glassDirt[i] = value;
        }
    }
}
