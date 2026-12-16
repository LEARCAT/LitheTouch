namespace HandwritingIme.Core.Models;

/// <summary>
/// 一个采样点。坐标单位由采集方决定（本工程使用 WPF 的设备无关像素 DIP）。
/// Pressure 为 0..1 的归一化压感，鼠标输入固定为 0.5，触控笔使用 StylusPoint 的压感。
/// </summary>
public readonly record struct InkPoint(float X, float Y, float Pressure = 0.5f, long Timestamp = 0)
{
    public bool IsValid => NmCompat.IsFinite(X) && NmCompat.IsFinite(Y);

    public double DistanceTo(InkPoint other)
    {
        var dx = (double)X - other.X;
        var dy = (double)Y - other.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    public InkPoint WithPressure(float pressure) => this with { Pressure = pressure };

    public override string ToString() => $"({X:0.##},{Y:0.##})";
}
