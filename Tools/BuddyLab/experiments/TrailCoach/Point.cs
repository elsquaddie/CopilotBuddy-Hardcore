using System.Numerics;
using System.Text.Json.Nodes;

internal readonly record struct Point(float X, float Y, float Z)
{
    public static Point Read(JsonNode obj) => new((float)obj["x"]!, (float)obj["y"]!, (float)obj["z"]!);
    public float Flat(Point other) => Vector2.Distance(new(X,Y), new(other.X,other.Y));
    public float Distance(Point other) => Vector3.Distance(new(X,Y,Z), new(other.X,other.Y,other.Z));
    public Point Toward(Point other, float distance)
    {
        float t = Math.Clamp(distance / Math.Max(.001f, Distance(other)), 0, 1);
        return new(X+(other.X-X)*t,Y+(other.Y-Y)*t,Z+(other.Z-Z)*t);
    }
}
