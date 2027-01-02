namespace OCStudio.Core;

internal static class VideoFormats
{
    // Classification is intentionally independent of installed playback codecs:
    // an unplayable original must still be importable and exportable unchanged.
    public static readonly string[] Extensions=[
        ".mp4",".m4v",".mov",".qt",".mkv",".webm",".avi",".divx",".wmv",".asf",
        ".mpg",".mpeg",".mpe",".mpv",".m1v",".m2v",".vob",".ts",".m2ts",".mts",".m2t",
        ".mxf",".flv",".f4v",".3gp",".3g2",".3gpp",".3gpp2",".ogv",".ogg",".ogm",
        ".rm",".rmvb",".dv",".dif",".mod",".tod",".h264",".264",".avc",".h265",".265",
        ".hevc",".vvc",".ivf",".av1",".mjpeg",".mjpg",".y4m",".nut",".wtv",".dvr-ms",
        ".amv",".bik",".smk",".gxf",".m4s",".vro",".m2p",".mjpg2",".mj2",".nsv"
    ];
    public static bool IsVideo(string path)=>Extensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
    public static void Check(Stream input)
    {
        if(input.Length==0)throw new InvalidDataException("无法导入空视频文件。");
    }
}
