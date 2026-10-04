using UnityEngine;

// One fixed route's road, as the scene builder read it from the route model(s)
// (PlayerSceneSetup.SetupRoutes): the bus's carriageway center line in route space, driving
// direction first to last, one point per cross-section. A long route comes in sections (a
// model each); while the bus is in one, the world's origin is at that section's origin
// (WorldOrigin) - kept to whole 1024 m steps so the ground's texture tiling doesn't jump.
public class RoutePath : ScriptableObject
{
    public string title;                 // "Ankara - Eskişehir"
    public Vector3[] points = new Vector3[0];
    public float width = 12f;            // the carriageway
    public float startDistance = 40f;    // meters in, where the terminal is
    public float townUntil = 16000f;     // meters of city streets at the start (slower traffic)
    public float[] sectionStarts = { 0f };                // route meters where each section begins
    public Vector3[] sectionOrigins = { Vector3.zero };   // the world's origin while in it

    // Stretches (route meters, from - to) where no stop may stand on the right: an added lane
    // on the shoulder, a slip road joining, a bridge, a tunnel, an overpass's piers.
    public Vector2[] noStops = new Vector2[0];

    // Stretches (route meters) where an added lane runs along the right edge (the shoulder
    // lane of a three-lane road): the road's right edge is 'addedLaneWidth' further out there -
    // stops, signs, the radar and the police stand past it, and the bus pulls into it to stop.
    public Vector2[] addedLaneRight = new Vector2[0];
    public float addedLaneWidth = 3f;

    public float ExtraRightAt(float distance)
    {
        foreach (Vector2 range in addedLaneRight)
        {
            if (distance >= range.x && distance <= range.y)
                return addedLaneWidth;
        }
        return 0f;
    }

    // 'distance', or the nearest spot clear of those stretches: on past one (up to 'reach'
    // meters), else back before it.
    public float ClearForStop(float distance, float reach = 700f)
    {
        float forward = distance;
        for (int guard = 0; guard < 16; guard++)
        {
            bool moved = false;
            foreach (Vector2 range in noStops)
            {
                if (forward > range.x && forward < range.y)
                {
                    forward = range.y + 1f;
                    moved = true;
                }
            }
            if (!moved)
                break;
        }
        if (forward - distance <= reach)
            return forward;
        float back = distance;
        for (int guard = 0; guard < 16; guard++)
        {
            bool moved = false;
            foreach (Vector2 range in noStops)
            {
                if (back > range.x && back < range.y)
                {
                    back = range.x - 1f;
                    moved = true;
                }
            }
            if (!moved)
                break;
        }
        return back;
    }

    public int SectionCount =>Mathf.Max(1, Mathf.Min(sectionStarts.Length, sectionOrigins.Length));

    // The section a point this far along the route is in.
    public int SectionAt(float distance)
    {
        int section = 0;
        for (int i = 1; i < SectionCount; i++)
        {
            if (distance >= sectionStarts[i])
                section = i;
        }
        return section;
    }

    public Vector3 OriginOf(int section) => SectionCount > 1 ? sectionOrigins[Mathf.Clamp(section, 0, SectionCount - 1)] : Vector3.zero;
}
