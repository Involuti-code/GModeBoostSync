using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace GModeBoostSync
{
    internal static class Program
    {
        private const string AwccLogDir = @"C:\ProgramData\Dell\AWPerformance.SCSubAgent";
        private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00";
        private const string PerfBoostMode = "be337238-0d82-4146-a960-4f3749d470c7";
        private const string ProcFreqMax = "75b0ae3f-bce0-45a7-8c89-c9611c25e100";

        // 0 = Desabilitado (clock base frio no modo Normal / Boot)
        // 2 = Agressivo (boost maximo quando o Botao G esta LIGADO; use 4 para Eficiencia Agressiva)
        private const int BoostOffMode = 0;
        private const int BoostOnMode = 2;

        // Intervalo leve de checagem incremental do ponteiro EOF (400ms -> <0.01% CPU)
        private const int PollIntervalMs = 400;
        private const int RotationCheckTicks = 25; // a cada ~10s verifica se o AWCC rotacionou o log

        private static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly string LogFile = Path.Combine(AppDir, "gmode_sync.log");

        // Ex: 2026.12.19 19:26:47.811 [16924] ... RaiseGKModeChange [True]
        private static readonly Regex GModeLineRegex = new Regex(
            @"^(\d{4}\.\d{2}\.\d{2}\s+\d{2}:\d{2}:\d{2}\.\d{3}).*?RaiseGKModeChange\s+\[(True|False)\]",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

        private static int _lastAppliedBoost = -1;
        private static DateTime _bootTime;
        private static string _activeLogPath;
        private static long _activeLogPos;

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\GModeBoostSync_v2", out createdNew))
            {
                if (!createdNew) return;

                Directory.CreateDirectory(AppDir);
                _bootTime = DateTime.Now.AddMilliseconds(-(double)GetTickCount64());
                Log("=== GModeBoostSync v2 iniciado (PID=" + Process.GetCurrentProcess().Id + " | Boot=" + _bootTime.ToString("yyyy-MM-dd HH:mm:ss") + ") ===");

                // Ao encerrar sessao / reiniciar, garante PERFBOOSTMODE=0 para o proximo boot ja iniciar frio
                SystemEvents.SessionEnding += (s, e) =>
                {
                    try
                    {
                        ApplyBoostMode(BoostOffMode, "SessionEnding -> garantindo proximo boot frio");
                        _lastAppliedBoost = BoostOffMode;
                    }
                    catch { }
                };

                // Leitura inicial e posicionamento no EOF do arquivo mais recente do AWCC
                InitializeAndSync();

                int ticks = 0;
                while (true)
                {
                    Thread.Sleep(PollIntervalMs);
                    ticks++;

                    try
                    {
                        if (string.IsNullOrEmpty(_activeLogPath) || ticks >= RotationCheckTicks)
                        {
                            ticks = 0;
                            string latest = FindLatestAwccLog();
                            if (!string.IsNullOrEmpty(latest) && !string.Equals(latest, _activeLogPath, StringComparison.OrdinalIgnoreCase))
                            {
                                _activeLogPath = latest;
                                _activeLogPos = 0;
                                Log("Arquivo de log ativo atualizado: " + Path.GetFileName(_activeLogPath));
                            }
                        }

                        if (!string.IsNullOrEmpty(_activeLogPath))
                        {
                            ReadNewChunkAndSync();
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("AVISO no loop: " + ex.Message);
                        Thread.Sleep(2000);
                    }
                }
            }
        }

        private static void InitializeAndSync()
        {
            _activeLogPath = FindLatestAwccLog();
            bool gModeActive = false;

            if (!string.IsNullOrEmpty(_activeLogPath))
            {
                try
                {
                    using (var fs = new FileStream(_activeLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        long len = fs.Length;
                        int toRead = (int)Math.Min(65536, len);
                        fs.Seek(len - toRead, SeekOrigin.Begin);
                        byte[] buf = new byte[toRead];
                        int read = fs.Read(buf, 0, toRead);
                        _activeLogPos = len;

                        string tail = Encoding.UTF8.GetString(buf, 0, read);
                        bool? parsed = ParseLastGModeAfterBoot(tail);
                        if (parsed.HasValue) gModeActive = parsed.Value;
                    }
                    Log("Acompanhando (tail incremental): " + Path.GetFileName(_activeLogPath) + " (EOF=" + _activeLogPos + ")");
                }
                catch (Exception ex)
                {
                    Log("AVISO na leitura inicial: " + ex.Message);
                }
            }

            int target = gModeActive ? BoostOnMode : BoostOffMode;
            ApplyBoostMode(target, gModeActive ? "Inicial: GKey (Botao G LIGADO)" : "Inicial: Normal (Botao G DESLIGADO)");
            _lastAppliedBoost = target;
        }

        private static void ReadNewChunkAndSync()
        {
            using (var fs = new FileStream(_activeLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long len = fs.Length;
                if (len == _activeLogPos) return;

                // Se o arquivo foi truncado/rotacionado no mesmo nome, recomeca do inicio
                if (len < _activeLogPos) _activeLogPos = 0;

                // Debounce curto (200ms) para absorver micro-bounce da tecla G (ex: ~138ms entre False->True)
                Thread.Sleep(200);
                len = fs.Length;
                if (len <= _activeLogPos) return;

                long delta = len - _activeLogPos;
                if (delta > 262144)
                {
                    _activeLogPos = len - 65536;
                    delta = 65536;
                }

                fs.Seek(_activeLogPos, SeekOrigin.Begin);
                byte[] buf = new byte[delta];
                int read = fs.Read(buf, 0, (int)delta);
                _activeLogPos += read;

                if (read <= 0) return;

                string chunk = Encoding.UTF8.GetString(buf, 0, read);
                bool? parsed = ParseLastGModeAfterBoot(chunk);
                if (!parsed.HasValue) return;

                int target = parsed.Value ? BoostOnMode : BoostOffMode;
                if (target != _lastAppliedBoost)
                {
                    ApplyBoostMode(target, parsed.Value ? "GKey (Botao G LIGADO)" : "Normal (Botao G DESLIGADO)");
                    _lastAppliedBoost = target;
                }
            }
        }

        private static string FindLatestAwccLog()
        {
            if (!Directory.Exists(AwccLogDir)) return null;
            var latest = new DirectoryInfo(AwccLogDir)
                .GetFiles("AWPerformance.SCSubAgent.*.log")
                .Where(f => !f.Name.EndsWith("Manifest.log", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            return latest != null ? latest.FullName : null;
        }

        private static bool? ParseLastGModeAfterBoot(string text)
        {
            var matches = GModeLineRegex.Matches(text);
            if (matches.Count == 0) return null;

            Match last = matches[matches.Count - 1];
            DateTime ts;
            if (DateTime.TryParseExact(last.Groups[1].Value, "yyyy.MM.dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out ts))
            {
                if (ts < _bootTime.AddSeconds(-10)) return null;
            }
            return string.Equals(last.Groups[2].Value, "True", StringComparison.OrdinalIgnoreCase);
        }

        private static void ApplyBoostMode(int boostValue, string reason)
        {
            RunPowerCfg("/setacvalueindex SCHEME_CURRENT " + SubProcessor + " " + PerfBoostMode + " " + boostValue);
            RunPowerCfg("/setdcvalueindex SCHEME_CURRENT " + SubProcessor + " " + PerfBoostMode + " " + boostValue);
            if (boostValue > 0)
            {
                // Garante frequencia sem teto artificial na tomada quando o G-Mode esta ligado
                RunPowerCfg("/setacvalueindex SCHEME_CURRENT " + SubProcessor + " " + ProcFreqMax + " 0");
            }
            int rc = RunPowerCfg("/setactive SCHEME_CURRENT");
            Log("Aplicado PERFBOOSTMODE=" + boostValue + " (" + reason + ") | powercfg rc=" + rc);
        }

        private static int RunPowerCfg(string args)
        {
            var psi = new ProcessStartInfo("powercfg.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var p = Process.Start(psi))
            {
                if (p != null)
                {
                    p.WaitForExit(5000);
                    return p.ExitCode;
                }
            }
            return -1;
        }

        private static void Log(string msg)
        {
            try
            {
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 65536)
                {
                    string bak = LogFile + ".old";
                    if (File.Exists(bak)) File.Delete(bak);
                    File.Move(LogFile, bak);
                }
                File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " | " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }
}
