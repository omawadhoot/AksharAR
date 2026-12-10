using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Lightweight CSV benchmark logger for AksharAR evaluation.
/// Records per-scan latency stages (including actual gyroscope settling wait)
/// and per-word Devanagari akshara parse outputs to Application.persistentDataPath.
/// </summary>
public static class ScanBenchmarkLogger
{
    private static readonly Stopwatch totalSw = new Stopwatch();
    private static readonly Stopwatch stageSw = new Stopwatch();

    private static int scanIndex = 0;
    private static string scansCsvPath;
    private static string wordsCsvPath;
    private static bool initialized = false;
    private static bool isRecording = false;
    private static bool scanActive = false;

    public static bool IsRecording => isRecording;
    public static int RecordedScanCount => scanIndex;
    public static event Action<bool, int> OnRecordingStateChanged;

    public static bool ToggleRecording()
    {
        isRecording = !isRecording;
        if (isRecording)
        {
            EnsureInitialized();
            UnityEngine.Debug.Log($"[ScanBenchmarkLogger] Recording ENABLED ({scansCsvPath})");
        }
        else
        {
            scanActive = false;
            UnityEngine.Debug.Log($"[ScanBenchmarkLogger] Recording PAUSED (Total logged: {scanIndex})");
        }
        OnRecordingStateChanged?.Invoke(isRecording, scanIndex);
        return isRecording;
    }

    // Current scan metrics
    private static string currentMode = "Default";
    private static float currentTiltDeg = 0f;
    private static double settleDelayMs = 0;
    private static double gyroWaitMs = 0;
    private static int gyroWaitTriggered = 0;
    private static double captureAndCropMs = 0;
    private static double encodeAndResizeMs = 0;
    private static double payloadKb = 0;
    private static double cloudOcrMs = 0;
    private static double layoutParseMs = 0;
    private static double aksharaParseMs = 0;
    private static double overlayRenderMs = 0;

    private static void EnsureInitialized()
    {
        if (initialized) return;
        initialized = true;

        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string dir = Application.persistentDataPath;
        scansCsvPath = Path.Combine(dir, $"benchmark_scans_{stamp}.csv");
        wordsCsvPath = Path.Combine(dir, $"benchmark_words_{stamp}.csv");

        File.WriteAllText(
            scansCsvPath,
            "ScanIndex,TimestampIso,ReadingMode,TiltAngle_deg,SettleDelay_ms,GyroWait_ms,GyroWaitTriggered,FrameCaptureAndCrop_ms,EncodeAndResize_ms,Payload_KB,CloudOCR_ms,LayoutParse_ms,AksharaParse_ms,OverlayRender_ms,TotalEndToEnd_ms,LineCount,WordCount,DevanagariWordCount,ConjunctWordCount\n",
            Encoding.UTF8);

        File.WriteAllText(
            wordsCsvPath,
            "ScanIndex,ReadingMode,Word,HasHalant,AksharaCount,ParsedAksharas\n",
            Encoding.UTF8);

        UnityEngine.Debug.Log($"[ScanBenchmarkLogger] Logging to:\n  {scansCsvPath}\n  {wordsCsvPath}");
    }

    public static void BeginScan(string readingMode, float tiltAngleDeg)
    {
        if (!isRecording) { scanActive = false; return; }
        EnsureInitialized();
        scanActive = true;
        scanIndex++;
        currentMode = string.IsNullOrEmpty(readingMode) ? "Default" : readingMode;
        currentTiltDeg = tiltAngleDeg;

        settleDelayMs = 0;
        gyroWaitMs = 0;
        gyroWaitTriggered = 0;
        captureAndCropMs = 0;
        encodeAndResizeMs = 0;
        payloadKb = 0;
        cloudOcrMs = 0;
        layoutParseMs = 0;
        aksharaParseMs = 0;
        overlayRenderMs = 0;

        totalSw.Restart();
        stageSw.Restart();
    }

    public static void MarkSettleDelayEnd()
    {
        if (!scanActive) return;
        settleDelayMs = stageSw.Elapsed.TotalMilliseconds;
        stageSw.Restart();
    }

    public static void MarkGyroWaitEnd(bool waitedForGyro)
    {
        if (!scanActive) return;
        gyroWaitMs = stageSw.Elapsed.TotalMilliseconds;
        gyroWaitTriggered = waitedForGyro ? 1 : 0;
        stageSw.Restart();
    }

    public static void MarkCaptureAndCropEnd()
    {
        if (!scanActive) return;
        captureAndCropMs = stageSw.Elapsed.TotalMilliseconds;
        stageSw.Restart();
    }

    public static void MarkEncodeEnd(int payloadBytes)
    {
        if (!scanActive) return;
        encodeAndResizeMs = stageSw.Elapsed.TotalMilliseconds;
        payloadKb = payloadBytes / 1024.0;
        stageSw.Restart();
    }

    public static void MarkCloudOcrEnd()
    {
        if (!scanActive) return;
        cloudOcrMs = stageSw.Elapsed.TotalMilliseconds;
        stageSw.Restart();
    }

    public static void MarkLayoutParseEnd()
    {
        if (!scanActive) return;
        layoutParseMs = stageSw.Elapsed.TotalMilliseconds;
        stageSw.Restart();
    }

    public static void FinishScanAndLog(List<DetectedTextLine> detectedLines, double renderMs)
    {
        if (!scanActive) return;
        scanActive = false;
        EnsureInitialized();
        overlayRenderMs = renderMs;

        // Time the Devanagari akshara parser directly over all extracted words
        Stopwatch parseSw = Stopwatch.StartNew();
        int totalWords = 0;
        int devanagariWords = 0;
        int conjunctWords = 0;
        StringBuilder wordRows = new StringBuilder();

        if (detectedLines != null)
        {
            foreach (var line in detectedLines)
            {
                if (string.IsNullOrWhiteSpace(line.text)) continue;
                string[] words = line.text.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string rawWord in words)
                {
                    totalWords++;
                    bool hasDeva = false;
                    bool hasHalant = false;
                    for (int k = 0; k < rawWord.Length; k++)
                    {
                        char c = rawWord[k];
                        if (c >= '\u0900' && c <= '\u097F') hasDeva = true;
                        if (c == '\u094D') hasHalant = true;
                    }

                    if (!hasDeva) continue;
                    devanagariWords++;
                    if (hasHalant) conjunctWords++;

                    List<string> akshars = DevanagariSyllableParser.SplitIntoAkshars(rawWord);
                    string joined = string.Join("|", akshars);
                    wordRows.AppendFormat(
                        CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4},{5}\n",
                        scanIndex,
                        EscapeCsv(currentMode),
                        EscapeCsv(rawWord),
                        hasHalant ? 1 : 0,
                        akshars.Count,
                        EscapeCsv(joined));
                }
            }
        }
        parseSw.Stop();
        aksharaParseMs = parseSw.Elapsed.TotalMilliseconds;
        double totalMs = totalSw.Elapsed.TotalMilliseconds;

        string scanRow = string.Format(
            CultureInfo.InvariantCulture,
            "{0},{1},{2},{3:F2},{4:F2},{5:F2},{6},{7:F2},{8:F2},{9:F1},{10:F2},{11:F2},{12:F3},{13:F2},{14:F2},{15},{16},{17},{18}\n",
            scanIndex,
            DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            EscapeCsv(currentMode),
            currentTiltDeg,
            settleDelayMs,
            gyroWaitMs,
            gyroWaitTriggered,
            captureAndCropMs,
            encodeAndResizeMs,
            payloadKb,
            cloudOcrMs,
            layoutParseMs,
            aksharaParseMs,
            overlayRenderMs,
            totalMs,
            detectedLines != null ? detectedLines.Count : 0,
            totalWords,
            devanagariWords,
            conjunctWords);

        try
        {
            File.AppendAllText(scansCsvPath, scanRow, Encoding.UTF8);
            if (wordRows.Length > 0)
            {
                File.AppendAllText(wordsCsvPath, wordRows.ToString(), Encoding.UTF8);
            }
            UnityEngine.Debug.Log($"[ScanBenchmarkLogger] Scan #{scanIndex} ({currentMode}): Total={totalMs:F1}ms (Settle={settleDelayMs:F1}, Gyro={gyroWaitMs:F1}, CapCrop={captureAndCropMs:F1}, Enc={encodeAndResizeMs:F1}, OCR={cloudOcrMs:F1}, Layout={layoutParseMs:F1}, Parse={aksharaParseMs:F2}, Render={overlayRenderMs:F1}) | Words={devanagariWords} (Conjuncts={conjunctWords})");
            OnRecordingStateChanged?.Invoke(isRecording, scanIndex);
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning($"[ScanBenchmarkLogger] Failed to write CSV: {ex.Message}");
        }
    }

    private static string EscapeCsv(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}
