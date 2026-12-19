using System.Globalization;

namespace FactorioMapRenderer.World;

/// <summary>
/// What an entity is connected to, as the export mod writes it (links_of in Assets/exporter/control.lua): parts
/// separated by spaces, each a letter and its values. Sides are 0 north, 1 east, 2 south, 3 west.
/// </summary>
internal sealed class EntityLinks
{
    /// <summary>A machine's pipe connection: the tile it leads to, from the machine's position.</summary>
    public readonly record struct Port(int Side, float X, float Y, bool Connected, int FluidBox);

    /// <summary>A reactor's heat connection, with the tile it lies on from the reactor's position.</summary>
    public readonly record struct Heat(int Index, bool Connected, float X, float Y);

    /// <summary>The connected sides of a pipe, heat pipe or wall: bits 1, 2, 4, 8; null when the export does not say.</summary>
    public int? Sides { get; private set; }

    /// <summary>The sides of a wall with a gate next to it, as bits.</summary>
    public int Gates { get; private set; }

    /// <summary>The side a curved belt is fed from; null for a straight one.</summary>
    public int? CurveFrom { get; private set; }

    /// <summary>The open ends of a belt: whether it is the start, and for splitters which lane (0 left, 1 right).</summary>
    public List<(bool Start, int? Lane)> OpenEnds { get; } = [];

    public List<Port> Ports { get; } = [];
    public List<Heat> HeatConnections { get; } = [];

    /// <summary>A fusion reactor's connections: the place and which of its pictures it shows.</summary>
    public List<(int Place, int Frame)> Reactor { get; } = [];

    /// <summary>Reads the links of an entity; null gives an entity without any.</summary>
    public static EntityLinks Parse(string? text)
    {
        var links = new EntityLinks();
        foreach (string part in (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            float[] values = [.. part[1..].Split(':', StringSplitOptions.RemoveEmptyEntries).Select(v => float.Parse(v, CultureInfo.InvariantCulture))];
            switch (part[0])
            {
                case 'm' when values.Length == 1:
                    links.Sides = (int)values[0];
                    break;
                case 'g' when values.Length == 1:
                    links.Gates = (int)values[0];
                    break;
                case 'c' when values.Length == 1:
                    links.CurveFrom = (int)values[0];
                    break;
                case 's' or 'e':
                    links.OpenEnds.Add((part[0] == 's', values.Length > 0 ? (int)values[0] : null));
                    break;
                case 'p' when values.Length == 5:
                    links.Ports.Add(new Port((int)values[0], values[1], values[2], values[3] != 0, (int)values[4]));
                    break;
                case 'h' when values.Length == 4:
                    links.HeatConnections.Add(new Heat((int)values[0], values[1] != 0, values[2], values[3]));
                    break;
                case 'f' when values.Length == 2:
                    links.Reactor.Add(((int)values[0], (int)values[1]));
                    break;
            }
        }
        return links;
    }
}
