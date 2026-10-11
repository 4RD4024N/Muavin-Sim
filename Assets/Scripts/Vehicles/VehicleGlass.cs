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
    // The car shampoo's foam the brush leaves on it, cell by cell the same way: the hose (or the
    // washer and wipers) rinses it off, left alone it dries away in a few minutes.
    private readonly NetworkList<byte> glassFoam = new NetworkList<byte>();
    private float[] glassFoamServer;
    private float foamFlushAt;
    private const float FoamDriesPerSecond = 1f / 240f;

    public NetworkList<byte> GlassDirtList => glassDirt;
    public NetworkList<byte> GlassFoamList => glassFoam;
    public bool HasGlassCells => glassDirt != null && glassDirt.Count == GlassColumns * GlassRows;
    public bool HasFoamCells => glassFoam != null && glassFoam.Count == GlassColumns * GlassRows;

    public float GlassDirtCell(int column, int row) => HasGlassCells ? glassDirt[row * GlassColumns + column] / 255f : 0f;
    public float GlassFoamCell(int column, int row) => HasFoamCells ? glassFoam[row * GlassColumns + column] / 255f : 0f;

    public bool AnyGlassFoam
    {
        get
        {
            if (!HasFoamCells)
                return false;
            for (int i = 0; i < glassFoam.Count; i++)
            {
                if (glassFoam[i] > 3)
                    return true;
            }
            return false;
        }
    }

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
        if (glassFoamServer == null)
        {
            glassFoamServer = new float[GlassColumns * GlassRows];
            glassFoam.Clear();
            for (int i = 0; i < glassFoamServer.Length; i++)
                glassFoam.Add(0);
        }
        return true;
    }

    // Server: foam left by a soapy brush at 'at', thickest under its middle.
    public void ServerFoamGlass(Vector2 at, Vector2 halfSize, float radius, float amount)
    {
        if (!ServerGlassReady())
            return;
        ForCellsAround(at, halfSize, radius, (i, falloff) => glassFoamServer[i] = Mathf.Min(1f, glassFoamServer[i] + amount * falloff));
        ServerFlushFoam(true);
    }

    // Server: water over the glass at 'at' (the hose) - the foam runs off, a little grime with it.
    public void ServerRinseGlass(Vector2 at, Vector2 halfSize, float radius, float amount)
    {
        if (!ServerGlassReady())
            return;
        ForCellsAround(at, halfSize, radius, (i, falloff) =>
        {
            glassFoamServer[i] = Mathf.Max(0f, glassFoamServer[i] - amount * 6f * falloff);
            glassDirtServer[i] = Mathf.Max(0f, glassDirtServer[i] - amount * falloff);
        });
        ServerFlushFoam(true);
        ServerFlushGlass(true);
    }

    // Server, every frame: the foam drying where it's left, and the washer with the wipers going
    // rinsing it out of their sweep.
    public void ServerFoamStep(float dt, bool washing)
    {
        if (!ServerGlassReady())
            return;
        bool any = false;
        for (int row = 0; row < GlassRows; row++)
        {
            for (int column = 0; column < GlassColumns; column++)
            {
                int i = row * GlassColumns + column;
                if (glassFoamServer[i] <= 0f)
                    continue;
                float loss = FoamDriesPerSecond + (washing && InWiperSweep(column, row) ? 0.8f : 0f);
                glassFoamServer[i] = Mathf.Max(0f, glassFoamServer[i] - loss * dt);
                any = true;
            }
        }
        if (any)
            ServerFlushFoam(false);
    }

    private void ForCellsAround(Vector2 at, Vector2 halfSize, float radius, System.Action<int, float> apply)
    {
        float cellW = halfSize.x * 2f / GlassColumns, cellH = halfSize.y * 2f / GlassRows;
        for (int row = 0; row < GlassRows; row++)
        {
            for (int column = 0; column < GlassColumns; column++)
            {
                Vector2 middle = new Vector2(-halfSize.x + (column + 0.5f) * cellW, -halfSize.y + (row + 0.5f) * cellH);
                float distance = Vector2.Distance(middle, at);
                if (distance <= radius)
                    apply(row * GlassColumns + column, Mathf.Lerp(1f, 0.35f, distance / radius));
            }
        }
    }

    private void ServerFlushFoam(bool now)
    {
        if (!now && Time.time < foamFlushAt)
            return;
        foamFlushAt = Time.time + 0.5f;
        for (int i = 0; i < glassFoamServer.Length && i < glassFoam.Count; i++)
        {
            byte value = (byte)Mathf.Clamp(Mathf.RoundToInt(glassFoamServer[i] * 255f), 0, 255);
            if (glassFoam[i] != value)
                glassFoam[i] = value;
        }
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
