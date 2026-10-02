using UnityEngine;

public class BaggageGrid3D
{
    // Stores which item occupies each cell (null = empty) rather than a plain bool, so
    // support checks can tell not just that a cell is covered but by what - stacking is
    // only valid when the whole base area is covered by a single baggage type.
    private readonly BaggageItemData[,,] occupant;
    // Cells taken by the bus itself (a stairwell reaching into the bay): never free, and
    // nothing rests on them.
    private readonly bool[,,] blocked;
    public Vector3Int Size { get; }

    public BaggageGrid3D(Vector3Int size)
    {
        Size = size;
        occupant = new BaggageItemData[size.x, size.y, size.z];
        blocked = new bool[size.x, size.y, size.z];
    }

    public void Block(Vector3Int cell) => blocked[cell.x, cell.y, cell.z] = true;

    public bool InBounds(Vector3Int origin, Vector3Int itemSize)
    {
        return origin.x >= 0 && origin.y >= 0 && origin.z >= 0 &&
               origin.x + itemSize.x <= Size.x &&
               origin.y + itemSize.y <= Size.y &&
               origin.z + itemSize.z <= Size.z;
    }

    public bool HasCollision(Vector3Int origin, Vector3Int itemSize)
    {
        for (int x = origin.x; x < origin.x + itemSize.x; x++)
            for (int y = origin.y; y < origin.y + itemSize.y; y++)
                for (int z = origin.z; z < origin.z + itemSize.z; z++)
                    if (occupant[x, y, z] != null || blocked[x, y, z]) return true;
        return false;
    }

    // A baggage item floating mid-air looks wrong, so every cell directly beneath it must
    // already be occupied (or it must sit on the compartment floor at z == 0) - and every
    // one of those supporting cells must belong to the same baggage type. A large bag
    // resting partly on a small bag and partly on a medium bag isn't considered supported,
    // even if together they cover the whole base area, since real mismatched bags wouldn't
    // form a stable, flat surface to rest on.
    public bool IsSupported(Vector3Int origin, Vector3Int itemSize)
    {
        if (origin.z == 0) return true;

        int belowZ = origin.z - 1;
        BaggageItemData supportType = null;
        for (int x = origin.x; x < origin.x + itemSize.x; x++)
        {
            for (int y = origin.y; y < origin.y + itemSize.y; y++)
            {
                BaggageItemData below = occupant[x, y, belowZ];
                if (below == null) return false;
                if (supportType == null) supportType = below;
                else if (below != supportType) return false;
            }
        }

        return true;
    }

    public bool CanPlace(Vector3Int origin, Vector3Int itemSize)
        => InBounds(origin, itemSize) && !HasCollision(origin, itemSize) && IsSupported(origin, itemSize);

    public void Place(Vector3Int origin, Vector3Int itemSize, BaggageItemData data)
    {
        for (int x = origin.x; x < origin.x + itemSize.x; x++)
            for (int y = origin.y; y < origin.y + itemSize.y; y++)
                for (int z = origin.z; z < origin.z + itemSize.z; z++)
                    occupant[x, y, z] = data;
    }

    public void Remove(Vector3Int origin, Vector3Int itemSize)
    {
        for (int x = origin.x; x < origin.x + itemSize.x; x++)
            for (int y = origin.y; y < origin.y + itemSize.y; y++)
                for (int z = origin.z; z < origin.z + itemSize.z; z++)
                    occupant[x, y, z] = null;
    }

    public Vector3Int ClampOrigin(Vector3Int origin, Vector3Int itemSize)
    {
        return new Vector3Int(
            Mathf.Clamp(origin.x, 0, Mathf.Max(0, Size.x - itemSize.x)),
            Mathf.Clamp(origin.y, 0, Mathf.Max(0, Size.y - itemSize.y)),
            Mathf.Clamp(origin.z, 0, Mathf.Max(0, Size.z - itemSize.z)));
    }

    // The player aims at an (x, y) footprint, not a precise height, so placement drops
    // the item onto the highest supported layer under that footprint - like setting a
    // real bag down and letting it rest on whatever is already stacked there.
    public bool TryPlaceAtColumn(Vector3Int xyOrigin, Vector3Int itemSize, out Vector3Int placedOrigin)
    {
        Vector3Int clamped = ClampOrigin(new Vector3Int(xyOrigin.x, xyOrigin.y, 0), itemSize);

        for (int z = 0; z <= Size.z - itemSize.z; z++)
        {
            var origin = new Vector3Int(clamped.x, clamped.y, z);
            if (CanPlace(origin, itemSize))
            {
                placedOrigin = origin;
                return true;
            }
        }

        placedOrigin = default;
        return false;
    }

    // z iterates outermost so the floor layer fills before any layer above it is tried,
    // matching how bags actually stack in a real compartment.
    public bool TryAutoPlace(Vector3Int itemSize, BaggageItemData data, out Vector3Int placedOrigin)
    {
        for (int z = 0; z <= Size.z - itemSize.z; z++)
            for (int y = 0; y <= Size.y - itemSize.y; y++)
                for (int x = 0; x <= Size.x - itemSize.x; x++)
                {
                    var origin = new Vector3Int(x, y, z);
                    if (CanPlace(origin, itemSize))
                    {
                        Place(origin, itemSize, data);
                        placedOrigin = origin;
                        return true;
                    }
                }

        placedOrigin = default;
        return false;
    }
}
