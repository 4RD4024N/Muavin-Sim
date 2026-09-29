using Unity.Netcode;

public enum BaggageSizeCategory
{
    Small,
    Medium,
    Large,
}

// Fixed 4-slot struct (not a NetworkList<T> of a custom type) so it can go straight into a
// NetworkVariable<T> as a plain blittable value - enums, bytes and a slot count are all
// Netcode can serialize automatically without writing per-field wire logic for what is, at
// most, 4 small entries. Each slot's code is a 3-digit number (100-999) rather than a
// string, so the whole struct stays blittable and doesn't need Unity.Collections'
// FixedString just to hand a passenger's bag a label.
// [System.Serializable] is needed separately from INetworkSerializable - the former is
// Unity's own editor/YAML serializer (what lets PlayerSceneSetup bake a generated ticket
// into the scene file via a private [SerializeField]), the latter is Netcode's wire
// format for replicating the NetworkVariable<PassengerTicket> at runtime. Without it here,
// the ticket assigned at edit time was silently dropped from the saved scene.
[System.Serializable]
public struct PassengerTicket : INetworkSerializable, System.IEquatable<PassengerTicket>
{
    public byte bagCount;
    // Index into BusInterior's seats (shown to players as seatIndex + 1).
    public byte seatIndex;
    public BaggageSizeCategory size0;
    public byte color0;
    public short code0;
    public bool delivered0;
    public BaggageSizeCategory size1;
    public byte color1;
    public short code1;
    public bool delivered1;
    public BaggageSizeCategory size2;
    public byte color2;
    public short code2;
    public bool delivered2;
    public BaggageSizeCategory size3;
    public byte color3;
    public short code3;
    public bool delivered3;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref bagCount);
        serializer.SerializeValue(ref seatIndex);
        serializer.SerializeValue(ref size0);
        serializer.SerializeValue(ref color0);
        serializer.SerializeValue(ref code0);
        serializer.SerializeValue(ref delivered0);
        serializer.SerializeValue(ref size1);
        serializer.SerializeValue(ref color1);
        serializer.SerializeValue(ref code1);
        serializer.SerializeValue(ref delivered1);
        serializer.SerializeValue(ref size2);
        serializer.SerializeValue(ref color2);
        serializer.SerializeValue(ref code2);
        serializer.SerializeValue(ref delivered2);
        serializer.SerializeValue(ref size3);
        serializer.SerializeValue(ref color3);
        serializer.SerializeValue(ref code3);
        serializer.SerializeValue(ref delivered3);
    }

    public BaggageSizeCategory GetSize(int index) => index switch
    {
        0 => size0,
        1 => size1,
        2 => size2,
        _ => size3,
    };

    public byte GetColorIndex(int index) => index switch
    {
        0 => color0,
        1 => color1,
        2 => color2,
        _ => color3,
    };

    public short GetCode(int index) => index switch
    {
        0 => code0,
        1 => code1,
        2 => code2,
        _ => code3,
    };

    public bool GetDelivered(int index) => index switch
    {
        0 => delivered0,
        1 => delivered1,
        2 => delivered2,
        _ => delivered3,
    };

    private void SetDelivered(int index, bool value)
    {
        switch (index)
        {
            case 0: delivered0 = value; break;
            case 1: delivered1 = value; break;
            case 2: delivered2 = value; break;
            default: delivered3 = value; break;
        }
    }

    // -1 if no undelivered slot has this code - a delivered slot's code is left in place
    // (only its delivered flag flips) so the ticket keeps showing which code belonged to
    // which bag after handoff, but it can no longer match a second delivery attempt.
    public int FindUndeliveredSlot(short code)
    {
        for (int i = 0; i < bagCount; i++)
        {
            if (GetCode(i) == code && !GetDelivered(i))
                return i;
        }

        return -1;
    }

    // Server: a bag with this code went into (true) or came back out of (false) the bus's
    // luggage bay at the terminal - "delivered" there means loaded.
    public bool SetLoaded(short code, bool loaded)
    {
        for (int i = 0; i < bagCount; i++)
        {
            if (GetCode(i) == code)
            {
                SetDelivered(i, loaded);
                return true;
            }
        }
        return false;
    }

    public bool HasCode(short code)
    {
        for (int i = 0; i < bagCount; i++)
        {
            if (GetCode(i) == code)
                return true;
        }
        return false;
    }

    // At the destination every bag is owed back to its owner again.
    public void ClearDelivered()
    {
        for (int i = 0; i < 4; i++)
            SetDelivered(i, false);
    }

    public void SetSlot(int index, BaggageSizeCategory size, byte color, short code)
    {
        switch (index)
        {
            case 0: size0 = size; color0 = color; code0 = code; delivered0 = false; break;
            case 1: size1 = size; color1 = color; code1 = code; delivered1 = false; break;
            case 2: size2 = size; color2 = color; code2 = code; delivered2 = false; break;
            default: size3 = size; color3 = color; code3 = code; delivered3 = false; break;
        }
    }

    public bool TryDeliver(short code)
    {
        int slot = FindUndeliveredSlot(code);
        if (slot < 0)
            return false;

        SetDelivered(slot, true);
        return true;
    }

    public bool AllDelivered()
    {
        for (int i = 0; i < bagCount; i++)
        {
            if (!GetDelivered(i))
                return false;
        }

        return true;
    }

    public bool Equals(PassengerTicket other)
    {
        return bagCount == other.bagCount && seatIndex == other.seatIndex
            && size0 == other.size0 && color0 == other.color0 && code0 == other.code0 && delivered0 == other.delivered0
            && size1 == other.size1 && color1 == other.color1 && code1 == other.code1 && delivered1 == other.delivered1
            && size2 == other.size2 && color2 == other.color2 && code2 == other.code2 && delivered2 == other.delivered2
            && size3 == other.size3 && color3 == other.color3 && code3 == other.code3 && delivered3 == other.delivered3;
    }
}
