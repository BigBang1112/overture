using System.Text;
using Overture.Contracts.Captures;

namespace Overture.Tests.Support;

/// <summary>Reads captured bodies from the files the proxy writes them to.</summary>
internal static class CapturedBodies
{
    public static async Task<byte[]> BytesAsync(CapturedBody body)
    {
        await using var file = body.OpenRead();
        if (file is null)
        {
            return [];
        }

        var bytes = new byte[Math.Min(body.Length, file.Length)];
        await file.ReadExactlyAsync(bytes);
        return bytes;
    }

    public static async Task<string> TextAsync(CapturedBody body)
    {
        return Encoding.UTF8.GetString(await BytesAsync(body));
    }

    /// <summary>Writes bytes to a new file in the test folder and describes them as a complete body.</summary>
    public static CapturedBody Write(byte[] bytes, string name)
    {
        var folder = Path.Combine(TestEnvironment.Root, "bodies");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{name}-{Guid.NewGuid():N}.body");
        File.WriteAllBytes(path, bytes);
        return new CapturedBody(bytes.Length, IsComplete: true, path);
    }
}
