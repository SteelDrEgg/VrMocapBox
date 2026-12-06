using System.Numerics;
using VrMocapBox.Adapters.SteamVR;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.SteamVR.Tests;

public class SteamVrMathTests
{
    // Row-vector System.Numerics matrix -> column-vector OpenVR style 3x4 (transpose).
    internal static Matrix34 ToMatrix34(Matrix4x4 m, Vector3 t) => new()
    {
        M00 = m.M11, M01 = m.M21, M02 = m.M31, M03 = t.X,
        M10 = m.M12, M11 = m.M22, M12 = m.M32, M13 = t.Y,
        M20 = m.M13, M21 = m.M23, M22 = m.M33, M23 = t.Z,
    };

    private static void AssertSameRotation(Quaternion expected, Quaternion actual)
    {
        Assert.InRange(MathF.Abs(Quaternion.Dot(expected, actual)), 0.99999f, 1.00001f);
        Assert.InRange(actual.Length(), 0.99999f, 1.00001f);
    }

    [Fact]
    public void Identity()
    {
        var (p, q) = SteamVrMath.MatrixToPose(Matrix34.Identity with { M03 = 1, M13 = 2, M23 = 3 });
        Assert.Equal(new Vector3(1, 2, 3), p);
        AssertSameRotation(Quaternion.Identity, q);
    }

    [Theory]
    [InlineData(1, 0, 0, 90)]
    [InlineData(0, 1, 0, 90)]
    [InlineData(0, 0, 1, 90)]
    [InlineData(1, 0, 0, -90)]
    [InlineData(0, 1, 0, -90)]
    [InlineData(0, 0, 1, -90)]
    [InlineData(1, 0, 0, 180)]
    [InlineData(0, 1, 0, 180)]
    [InlineData(0, 0, 1, 180)]
    [InlineData(1, 1, 0, 180)]
    [InlineData(0, 1, 1, 180)]
    [InlineData(1, 0, 1, 180)]
    public void AxisRotations(float x, float y, float z, float degrees)
    {
        var expected = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(x, y, z)), degrees * MathF.PI / 180f);
        var m = ToMatrix34(Matrix4x4.CreateFromQuaternion(expected), Vector3.Zero);
        AssertSameRotation(expected, SteamVrMath.MatrixToQuaternion(m));
    }

    [Fact]
    public void RandomRoundTrip()
    {
        var rnd = new Random(1234);
        for (int i = 0; i < 2000; i++)
        {
            var q = Quaternion.Normalize(new Quaternion((float)rnd.NextDouble() - .5f, (float)rnd.NextDouble() - .5f, (float)rnd.NextDouble() - .5f, (float)rnd.NextDouble() - .5f));
            if (q.Length() < 0.5f) continue;
            var t = new Vector3((float)rnd.NextDouble(), (float)rnd.NextDouble(), (float)rnd.NextDouble());
            var (p, r) = SteamVrMath.MatrixToPose(ToMatrix34(Matrix4x4.CreateFromQuaternion(q), t));
            Assert.Equal(t, p);
            AssertSameRotation(q, r);
            // Rotating a vector must agree with the matrix (column-vector convention).
            var v = new Vector3(0.3f, -0.7f, 0.5f);
            var viaMatrix = Vector3.Transform(v, Matrix4x4.CreateFromQuaternion(q));
            Assert.True(Vector3.Distance(viaMatrix, Vector3.Transform(v, r)) < 1e-4f);
        }
    }

    [Fact]
    public void DegenerateMatrixGivesIdentity()
    {
        AssertSameRotation(Quaternion.Identity, SteamVrMath.MatrixToQuaternion(new Matrix34()));
        AssertSameRotation(Quaternion.Identity, SteamVrMath.MatrixToQuaternion(new Matrix34 { M00 = float.NaN }));
    }

    [Fact]
    public void DeviceClassMapping()
    {
        Assert.Equal(DeviceClass.Hmd, SteamVrMath.MapDeviceClass(VrDeviceClass.Hmd));
        Assert.Equal(DeviceClass.Controller, SteamVrMath.MapDeviceClass(VrDeviceClass.Controller));
        Assert.Equal(DeviceClass.Tracker, SteamVrMath.MapDeviceClass(VrDeviceClass.GenericTracker));
        Assert.Equal(DeviceClass.TrackingReference, SteamVrMath.MapDeviceClass(VrDeviceClass.TrackingReference));
        Assert.Equal(DeviceClass.Unknown, SteamVrMath.MapDeviceClass(VrDeviceClass.Invalid));
        Assert.Equal(DeviceClass.Unknown, SteamVrMath.MapDeviceClass(VrDeviceClass.DisplayRedirect));
    }

    [Theory]
    [InlineData("VirtualMotionTracker", "X", true)]
    [InlineData("lighthouse", "VMT_3", true)]
    [InlineData("lighthouse", "vmt_3", true)]
    [InlineData("VrMocapBox", "X", true)]
    [InlineData("vrmocapbox", "X", true)]
    [InlineData("lighthouse", "VMB_0", true)]
    [InlineData("lighthouse", "vmb_7", true)]
    [InlineData("lighthouse", "LHR-1234", false)]
    [InlineData(null, null, false)]
    public void VirtualFilter(string? system, string? serial, bool expected) =>
        Assert.Equal(expected, SteamVrMath.IsVirtualDevice(system, serial));

    [Fact]
    public void InvertRigid_RoundTripsToIdentity()
    {
        // 90 degrees about Z plus a translation.
        var m = Matrix34.FromRowMajor([0, -1, 0, 1, 1, 0, 0, 2, 0, 0, 1, 3]);
        var inv = SteamVrMath.InvertRigid(m);
        var p = new Vector3(0.5f, -1.5f, 2f);
        var fwd = new Vector3(m.M00 * p.X + m.M01 * p.Y + m.M02 * p.Z + m.M03, m.M10 * p.X + m.M11 * p.Y + m.M12 * p.Z + m.M13, m.M20 * p.X + m.M21 * p.Y + m.M22 * p.Z + m.M23);
        var back = new Vector3(inv.M00 * fwd.X + inv.M01 * fwd.Y + inv.M02 * fwd.Z + inv.M03, inv.M10 * fwd.X + inv.M11 * fwd.Y + inv.M12 * fwd.Z + inv.M13, inv.M20 * fwd.X + inv.M21 * fwd.Y + inv.M22 * fwd.Z + inv.M23);
        Assert.True(Vector3.Distance(p, back) < 1e-5f);
        Assert.Equal(-2f, inv.M03, 4); // -R^T t: R^T = [[0,1,0],[-1,0,0],[0,0,1]], t=(1,2,3) -> (-2, 1, -3)
        Assert.Equal(1f, inv.M13, 4);
        Assert.Equal(-3f, inv.M23, 4);
    }

    [Fact]
    public void IsValidRigid_RejectsZeroAndNonFinite()
    {
        Assert.True(SteamVrMath.IsValidRigid(Matrix34.Identity));
        Assert.False(SteamVrMath.IsValidRigid(default));
        var nan = Matrix34.Identity; nan.M13 = float.NaN;
        Assert.False(SteamVrMath.IsValidRigid(nan));
    }
}
