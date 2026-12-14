using System.Buffers.Binary;
using System.Diagnostics;

namespace Overture.Demo;

/// <summary>Encodes frames as a looping GIF with ffmpeg, then gives each frame its own delay.</summary>
internal static class Gif
{
    /// <param name="frames">Named 0000.png, 0001.png, and on, in one folder.</param>
    public static async Task EncodeAsync(IReadOnlyList<Frame> frames, string path)
    {
        // One palette for the whole GIF, without dithering, keeps text sharp and flat colors exact. The frame rate
        // only orders the frames; their delays are written afterwards.
        var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var argument in (string[])
            [
                "-y", "-loglevel", "error", "-framerate", "10",
                "-i", Path.Combine(Path.GetDirectoryName(frames[0].Path)!, "%04d.png"),
                "-filter_complex",
                "split[a][b];[a]palettegen=max_colors=256:stats_mode=full:reserve_transparent=0[p];" +
                "[b][p]paletteuse=dither=none:diff_mode=rectangle",
                "-loop", "0", path
            ])
        {
            start.ArgumentList.Add(argument);
        }

        using (var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start."))
        {
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"ffmpeg exited with code {process.ExitCode}.");
            }
        }

        var gif = await File.ReadAllBytesAsync(path);
        SetDelays(gif, frames);
        await File.WriteAllBytesAsync(path, gif);
    }

    /// <summary>
    /// Writes each frame's duration into the graphic control extension before its image. ffmpeg's own delays come
    /// from rounded timestamps, which shift by a frame and drift.
    /// </summary>
    private static void SetDelays(byte[] gif, IReadOnlyList<Frame> frames)
    {
        // The header and logical screen descriptor, then the global color table if there is one.
        var position = 13;
        if ((gif[10] & 0x80) != 0)
        {
            position += 3 << ((gif[10] & 7) + 1);
        }

        var delays = 0;
        var images = 0;
        while (gif[position] != 0x3B)
        {
            switch (gif[position])
            {
                case 0x21 when gif[position + 1] == 0xF9:
                    if (delays == frames.Count)
                    {
                        throw new InvalidOperationException("ffmpeg wrote more frames than were recorded.");
                    }

                    BinaryPrimitives.WriteUInt16LittleEndian(gif.AsSpan(position + 4), (ushort)(frames[delays++].Milliseconds / 10));
                    position = SkipSubBlocks(gif, position + 2);
                    break;
                case 0x21:
                    position = SkipSubBlocks(gif, position + 2);
                    break;
                case 0x2C:
                    var flags = gif[position + 9];
                    position += 10;
                    if ((flags & 0x80) != 0)
                    {
                        position += 3 << ((flags & 7) + 1);
                    }

                    // The LZW minimum code size comes before the image data.
                    position = SkipSubBlocks(gif, position + 1);
                    images++;
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected GIF block 0x{gif[position]:X2} at {position}.");
            }
        }

        if (images != frames.Count || delays != frames.Count)
        {
            throw new InvalidOperationException(
                $"ffmpeg wrote {images} frames and {delays} delays for {frames.Count} recorded frames.");
        }
    }

    private static int SkipSubBlocks(byte[] gif, int position)
    {
        while (gif[position] != 0)
        {
            position += gif[position] + 1;
        }

        return position + 1;
    }
}
