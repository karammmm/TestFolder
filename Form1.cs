using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;

namespace EditBinManifestTool
{
    public partial class Form1 : XtraForm
    {
        private readonly ListBoxControl _listBoxFiles;
        private readonly ProgressBarControl _progressBar;
        private readonly SimpleButton _btnExecute;
        private readonly SimpleButton _btnClear;
        private readonly MemoEdit _memoLog;

        private readonly string _settingsPath;
        private string _lastFolderPath = string.Empty;

        // TODO: Adjust these tool paths to match the deployment environment.
        private string _editBinPath = @"C:\\Program Files (x86)\\Microsoft Visual Studio\\2019\\Professional\\VC\\Tools\\MSVC\\14.16.27023\\bin\\Hostx86\\x86\\editbin.exe";
        private string _manifestToolPath = @"C:\\Program Files (x86)\\Windows Kits\\10\\bin\\x86\\mt.exe";

        public Form1()
        {
            InitializeComponent();

            _settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Settings.xml");

            _listBoxFiles = new ListBoxControl
            {
                Dock = DockStyle.Top,
                Height = 200,
                AllowDrop = true
            };
            _listBoxFiles.DragEnter += ListBoxFiles_DragEnter;
            _listBoxFiles.DragDrop += ListBoxFiles_DragDrop;

            _progressBar = new ProgressBarControl
            {
                Dock = DockStyle.Top,
                Height = 30
            };
            _progressBar.Properties.Minimum = 0;
            _progressBar.Properties.Maximum = 100;

            _btnExecute = new SimpleButton
            {
                Text = "변환 실행",
                Dock = DockStyle.Top,
                Height = 40
            };
            _btnExecute.Click += async (s, e) => await ExecuteAsync();

            _btnClear = new SimpleButton
            {
                Text = "목록 지우기",
                Dock = DockStyle.Top,
                Height = 35
            };
            _btnClear.Click += (s, e) => _listBoxFiles.Items.Clear();

            _memoLog = new MemoEdit
            {
                Dock = DockStyle.Fill
            };
            _memoLog.Properties.ReadOnly = true;

            Controls.Add(_memoLog);
            Controls.Add(_btnExecute);
            Controls.Add(_btnClear);
            Controls.Add(_progressBar);
            Controls.Add(_listBoxFiles);

            Load += Form1_Load;
            FormClosing += Form1_FormClosing;
        }

        private void InitializeComponent()
        {
            this.SuspendLayout();
            this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 12F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(600, 450);
            this.Text = "EditBin + Manifest Merge 자동화";
            this.ResumeLayout(false);
        }

        private void Form1_Load(object sender, EventArgs e)
        {
            LoadSettings();
            UpdateProgress(0);
        }

        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            SaveSettings();
        }

        private void ListBoxFiles_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
            }
            else
            {
                e.Effect = DragDropEffects.None;
            }
        }

        private void ListBoxFiles_DragDrop(object sender, DragEventArgs e)
        {
            if (e.Data == null) return;

            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;

            foreach (var file in files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            {
                if (!_listBoxFiles.Items.Contains(file))
                {
                    _listBoxFiles.Items.Add(file);
                }
            }

            var firstFile = files.FirstOrDefault();
            if (!string.IsNullOrEmpty(firstFile))
            {
                _lastFolderPath = Path.GetDirectoryName(firstFile) ?? string.Empty;
            }
        }

        private async Task ExecuteAsync()
        {
            if (_listBoxFiles.ItemCount == 0)
            {
                XtraMessageBox.Show("처리할 EXE 파일이 없습니다.", "알림", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _btnExecute.Enabled = false;
            _btnClear.Enabled = false;
            _memoLog.Text = string.Empty;

            var files = _listBoxFiles.Items.Cast<object>().Select(item => item.ToString()).ToList();
            var total = files.Count;
            var currentFileIndex = 0;

            foreach (var file in files)
            {
                currentFileIndex++;
                AppendLog($"[INFO] {currentFileIndex}/{total} - {Path.GetFileName(file)} 처리 시작");

                var directory = Path.GetDirectoryName(file) ?? string.Empty;

                // 1. EditBin 실행
                var editBinArgs = $"/largeaddressaware \"{file}\"";
                var editBinResult = await RunProcessAsync(_editBinPath, editBinArgs, directory);
                AppendLogResult("EditBin", editBinResult);
                if (editBinResult.ExitCode != 0)
                {
                    AppendLog($"[ERROR] EditBin 실패로 인해 다음 파일로 넘어갑니다.");
                    continue;
                }

                // 2. Manifest Merge 실행 (MT.EXE)
                var manifestPath = Path.ChangeExtension(file, ".manifest");
                var mergedManifestPath = Path.Combine(directory, "merged.manifest");
                var manifestArgs = $"-manifest \"{manifestPath}\" -outputresource:\"{file}\";1 -out: \"{mergedManifestPath}\"";
                var manifestResult = await RunProcessAsync(_manifestToolPath, manifestArgs, directory);
                AppendLogResult("Manifest Merge", manifestResult);

                var progressValue = (int)Math.Round((double)currentFileIndex / total * 100.0);
                UpdateProgress(progressValue);
            }

            UpdateProgress(100);
            AppendLog("[INFO] 모든 변환이 완료되었습니다.");
            XtraMessageBox.Show("모든 변환이 완료되었습니다", "완료", MessageBoxButtons.OK, MessageBoxIcon.Information);

            _btnExecute.Enabled = true;
            _btnClear.Enabled = true;
        }

        private void UpdateProgress(int value)
        {
            if (InvokeRequired)
            {
                Invoke(new Action<int>(UpdateProgress), value);
            }
            else
            {
                _progressBar.Value = Math.Max(_progressBar.Properties.Minimum, Math.Min(value, _progressBar.Properties.Maximum));
            }
        }

        private async Task<ProcessResult> RunProcessAsync(string fileName, string arguments, string workingDirectory)
        {
            var result = new ProcessResult();

            if (!File.Exists(fileName))
            {
                result.ExitCode = -1;
                result.Error = $"실행 파일을 찾을 수 없습니다: {fileName}";
                return result;
            }

            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                var outputBuilder = new StringBuilder();
                var errorBuilder = new StringBuilder();

                process.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        lock (outputBuilder)
                        {
                            outputBuilder.AppendLine(e.Data);
                        }
                    }
                };

                process.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        lock (errorBuilder)
                        {
                            errorBuilder.AppendLine(e.Data);
                        }
                    }
                };

                try
                {
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    await Task.Run(() => process.WaitForExit());

                    result.ExitCode = process.ExitCode;
                    result.Output = outputBuilder.ToString();
                    result.Error = errorBuilder.ToString();
                }
                catch (Exception ex)
                {
                    result.ExitCode = -1;
                    result.Error = ex.ToString();
                }
            }

            return result;
        }

        private void AppendLog(string message)
        {
            if (_memoLog.InvokeRequired)
            {
                _memoLog.Invoke(new Action<string>(AppendLog), message);
                return;
            }

            _memoLog.Text += message + Environment.NewLine;
            _memoLog.SelectionStart = _memoLog.Text.Length;
            _memoLog.ScrollToCaret();
        }

        private void AppendLogResult(string step, ProcessResult result)
        {
            AppendLog($"[STEP] {step} 종료 코드: {result.ExitCode}");
            if (!string.IsNullOrWhiteSpace(result.Output))
            {
                AppendLog("[OUTPUT]");
                AppendLog(result.Output.Trim());
            }
            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                AppendLog("[ERROR LOG]");
                AppendLog(result.Error.Trim());
            }
        }

        private void LoadSettings()
        {
            if (!File.Exists(_settingsPath))
            {
                return;
            }

            try
            {
                var doc = XDocument.Load(_settingsPath);
                var root = doc.Element("Settings");
                if (root == null) return;

                _lastFolderPath = root.Element("LastFolder")?.Value ?? string.Empty;
                var editBinElement = root.Element("EditBinPath");
                if (editBinElement != null)
                {
                    _editBinPath = editBinElement.Value;
                }

                var mtElement = root.Element("ManifestToolPath");
                if (mtElement != null)
                {
                    _manifestToolPath = mtElement.Value;
                }

                var filesElement = root.Element("Files");
                if (filesElement != null)
                {
                    foreach (var fileElement in filesElement.Elements("File"))
                    {
                        var path = fileElement.Attribute("Path")?.Value;
                        if (!string.IsNullOrEmpty(path) && File.Exists(path) && !_listBoxFiles.Items.Contains(path))
                        {
                            _listBoxFiles.Items.Add(path);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppendLog("[ERROR] 설정 파일 로드 중 오류 발생");
                AppendLog(ex.ToString());
            }
        }

        private void SaveSettings()
        {
            try
            {
                var doc = new XDocument(
                    new XElement("Settings",
                        new XElement("LastFolder", _lastFolderPath ?? string.Empty),
                        new XElement("EditBinPath", _editBinPath ?? string.Empty),
                        new XElement("ManifestToolPath", _manifestToolPath ?? string.Empty),
                        new XElement("Files",
                            _listBoxFiles.Items.Cast<object>()
                                .Select(item => new XElement("File", new XAttribute("Path", item.ToString()))))
                    ));

                doc.Save(_settingsPath);
            }
            catch (Exception ex)
            {
                AppendLog("[ERROR] 설정 저장 중 오류 발생");
                AppendLog(ex.ToString());
            }
        }

        private sealed class ProcessResult
        {
            public int ExitCode { get; set; }
            public string Output { get; set; }
            public string Error { get; set; }
        }
    }
}
