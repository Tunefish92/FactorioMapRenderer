using System.Buffers.Binary;

namespace FactorioMapRenderer.Save;

/// <summary>
/// Factorio's property tree, the format of mod settings. Only its extent is read here: the game gets the bytes back
/// as they are. A node is its type (a byte), a flag, and its value; a string is an "is empty" byte, then its length
/// (a byte, or 0xFF and u32) and text; a list or dictionary a u32 count and per entry a key string and a node.
/// </summary>
internal static class PropertyTree
{
    /// <summary>The type byte of a dictionary.</summary>
    public const int Dictionary = 5;
    private const int MaxDepth = 32;

    /// <summary>The bytes of the dictionary at this position; null when none with entries begins there or it is cut off.</summary>
    public static byte[]? TryDictionary(byte[] data, int position)
    {
        if (position < 0 || position + 6 > data.Length || data[position] != Dictionary || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 2)) == 0)
        {
            return null;
        }
        int end = position;
        return SkipNode(data, ref end, 0) ? data[position..end] : null;
    }

    /// <summary>Moves past one node with all that is in it; false when it is no valid node.</summary>
    private static bool SkipNode(byte[] data, ref int position, int depth)
    {
        if (depth > MaxDepth || position + 2 > data.Length)
        {
            return false;
        }
        int type = data[position];
        position += 2;
        switch (type)
        {
            case 0: // nothing
                return true;
            case 1: // yes or no
                return Skip(data, ref position, 1);
            case 2 or 6 or 7: // a double, a signed or an unsigned 64-bit number
                return Skip(data, ref position, 8);
            case 3:
                return SkipString(data, ref position);
            case 4 or Dictionary:
                if (position + 4 > data.Length)
                {
                    return false;
                }
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position));
                position += 4;
                for (uint i = 0; i < count; i++)
                {
                    if (!SkipString(data, ref position) || !SkipNode(data, ref position, depth + 1))
                    {
                        return false;
                    }
                }
                return true;
            default:
                return false;
        }
    }

    /// <summary>Moves past a string; false when it reaches beyond the data.</summary>
    private static bool SkipString(byte[] data, ref int position)
    {
        if (position >= data.Length)
        {
            return false;
        }
        if (data[position++] != 0)
        {
            return true; // empty
        }
        if (position >= data.Length)
        {
            return false;
        }
        uint length = data[position++];
        if (length == 0xFF)
        {
            if (position + 4 > data.Length)
            {
                return false;
            }
            length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position));
            position += 4;
        }
        return Skip(data, ref position, length);
    }

    /// <summary>Moves on by this many bytes; false when there are not as many left.</summary>
    private static bool Skip(byte[] data, ref int position, uint count)
    {
        if (count > data.Length - position)
        {
            return false;
        }
        position += (int)count;
        return true;
    }
}
