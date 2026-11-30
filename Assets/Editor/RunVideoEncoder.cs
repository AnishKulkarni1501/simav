using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Media;
using UnityEngine;

/// <summary>
/// Encodes the JPG frames written by RunRecorder into an H.264 MP4 with Unity's own encoder:
///   Unity.exe -batchmode -quit -projectPath . -executeMethod RunVideoEncoder.EncodeFromCommandLine
///       -frames &lt;folder&gt; -out &lt;file.mp4&gt; [-fps 30]
/// </summary>
public static class RunVideoEncoder
{
    public static void EncodeFromCommandLine()
    {
        string[] args = Environment.GetCommandLineArgs();
        string frames = null, output = null;
        int fps = 30;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-frames") frames = args[i + 1];
            else if (args[i] == "-out") output = args[i + 1];
            else if (args[i] == "-fps") int.TryParse(args[i + 1], out fps);
        }
        try
        {
            Encode(frames, output, fps);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    public static void Encode(string frameFolder, string output, int fps)
    {
        string[] files = Directory.GetFiles(frameFolder, "frame_*.jpg").OrderBy(f => f).ToArray();
        if (files.Length == 0)
            throw new Exception("no frames in " + frameFolder);
        var probe = new Texture2D(2, 2);
        probe.LoadImage(File.ReadAllBytes(files[0]));
        int width = probe.width & ~1, height = probe.height & ~1;   // H.264 wants even sizes
        UnityEngine.Object.DestroyImmediate(probe);

        var attributes = new VideoTrackAttributes
        {
            frameRate = new MediaRational(fps),
            width = (uint)width,
            height = (uint)height,
            includeAlpha = false,
            bitRateMode = VideoBitrateMode.High
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
        var loaded = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        var frame = new Texture2D(width, height, TextureFormat.RGBA32, false);
        using (var encoder = new MediaEncoder(output, attributes))
        {
            for (int i = 0; i < files.Length; i++)
            {
                loaded.LoadImage(File.ReadAllBytes(files[i]));
                if (loaded.width == width && loaded.height == height && loaded.format == TextureFormat.RGBA32)
                    encoder.AddFrame(loaded);
                else
                {
                    frame.SetPixels(loaded.GetPixels(0, 0, width, height));
                    frame.Apply();
                    encoder.AddFrame(frame);
                }
                if (i % 900 == 0)
                    Debug.Log($"RunVideoEncoder: {i}/{files.Length}");
            }
        }
        Debug.Log($"RunVideoEncoder: wrote {files.Length} frames ({files.Length / (float)fps:F1} s) to {output}");
    }
}
