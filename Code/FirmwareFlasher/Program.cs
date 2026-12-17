using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class Program
{
    // Windows Shell folder dialogs require an STA message loop.
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new Flasher());
    }
}

sealed class Flasher : Form
{
    static readonly string History = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Esp32RemoteAgent", "Boards");
    static readonly string Defaults = Path.Combine(AppContext.BaseDirectory, "defaults.dat");
    readonly TextBox folder = new(), board = new(), ssid = new() { Text = "FX" }, server = new() { Text = "1.12.218.7" };
    readonly TextBox password = new() { UseSystemPasswordChar = true }, key = new() { UseSystemPasswordChar = true };
    readonly ComboBox port = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly NumericUpDown tunnels = new() { Minimum = 4, Maximum = 32, Value = 24 };
    readonly CheckBox erase = new() { Text = "烧录前擦除全部 Flash", Checked = true };
    readonly Label status = new() { TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.Teal };
    readonly TextBox log = new() { Dock = DockStyle.Fill, TabStop = false, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
        WordWrap = false, BackColor = Color.FromArgb(21, 35, 50), ForeColor = Color.Azure, Font = new Font("Consolas", 10) };
    readonly TableLayoutPanel fields = new() { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 8 };
    bool busy;

    public Flasher()
    {
        Text = "ESP32-S3  |  固件烧录助手";
        Font = new Font("Microsoft YaHei UI", 10);
        BackColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(840, 650);
        MinimumSize = new Size(790, 660);
        Padding = new Padding(20, 12, 20, 18);
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.Absolute, 52));
        panel.RowStyles.Add(new(SizeType.Absolute, 360));
        panel.RowStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(panel);
        panel.Controls.Add(new Label { Text = "ESP32-S3   /   设备烧录", Font = new Font(Font.FontFamily, 16, FontStyle.Bold),
            ForeColor = log.BackColor, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        panel.Controls.Add(fields, 0, 1);
        panel.Controls.Add(log, 0, 2);
        fields.ColumnStyles.Add(new(SizeType.Absolute, 128));
        fields.ColumnStyles.Add(new(SizeType.Percent, 50));
        fields.ColumnStyles.Add(new(SizeType.Absolute, 145));
        fields.ColumnStyles.Add(new(SizeType.Percent, 50));
        for (int i = 0; i < 8; i++) fields.RowStyles.Add(new(SizeType.Percent, 12.5f));
        void Put(Control c, int x, int y, int span = 1)
        {
            c.Dock = DockStyle.Fill;
            c.Margin = new Padding(3, 5, 3, 4);
            fields.Controls.Add(c, x, y);
            fields.SetColumnSpan(c, span);
        }
        void Field(string label, Control c, int x, int y, int span = 1)
        {
            Put(new Label { Text = label, TextAlign = ContentAlignment.MiddleRight }, x, y);
            Put(c, x + 1, y, span);
        }
        Button ActionButton(string title, Action action)
        {
            var button = new Button { Text = title, FlatStyle = FlatStyle.Flat, ForeColor = Color.Teal };
            button.Click += (_, _) => action();
            return button;
        }
        Field("固件目录", folder, 0, 0, 2);
        Put(ActionButton("选择文件夹…", () => {
            try {
                using var picker = new FolderBrowserDialog {
                    InitialDirectory = string.IsNullOrWhiteSpace(folder.Text) ? "" : Path.GetFullPath(folder.Text.Trim()),
                    Description = "选择固件源码目录或已编译的 build 目录",
                    UseDescriptionForTitle = true
                };
                if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath;
            } catch (Exception ex) {
                WriteLog($"无法打开文件夹选择窗口，请直接粘贴目录路径。{ex.Message}");
            }
        }), 3, 0);
        Field("串口", port, 0, 1);
        Put(ActionButton("刷新串口", RefreshPorts), 2, 1);
        Put(ActionButton("查看编号记录", () => {
            try {
                Directory.CreateDirectory(History);
                Process.Start(new ProcessStartInfo(History) { UseShellExecute = true });
            } catch (Exception ex) { MessageBox.Show(ex.Message); }
        }), 3, 1);
        Field("板号 BoardId", board, 0, 2);
        Put(ActionButton("下一个可用号", () => NextId(true)), 2, 2);
        Put(erase, 3, 2);
        Field("Wi-Fi 名称", ssid, 0, 3);
        Field("Wi-Fi 密码", password, 2, 3);
        Field("服务器地址", server, 0, 4);
        Field("设备密钥 BoardKey", key, 2, 4);
        Field("最大隧道数", tunnels, 0, 5);
        var reveal = new CheckBox { Text = "显示密码和密钥" };
        reveal.CheckedChanged += (_, _) => password.UseSystemPasswordChar = key.UseSystemPasswordChar = !reveal.Checked;
        Put(reveal, 2, 5);
        Put(ActionButton("登记已有板号", Register), 3, 5);
        Put(new Label { Text = "编号在本机当前用户下查重。仅编译不占号，开始擦写后保留编号。", TextAlign = ContentAlignment.MiddleLeft }, 0, 6, 4);
        Put(status, 0, 7, 2);
        var compile = ActionButton("仅编译", () => Run(true));
        var both = ActionButton("编译并烧录", () => Run(false));
        compile.Dock = both.Dock = DockStyle.Fill;
        var choices = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Padding = Padding.Empty };
        choices.ColumnStyles.Add(new(SizeType.Percent, 42));
        choices.ColumnStyles.Add(new(SizeType.Percent, 58));
        choices.Controls.Add(compile, 0, 0);
        choices.Controls.Add(both, 1, 0);
        compile.Margin = both.Margin = new Padding(3, 0, 3, 0);
        Put(choices, 3, 7);
        var flash = ActionButton("仅烧录", () => Run(false, true));
        flash.BackColor = Color.Teal;
        flash.ForeColor = Color.White;
        Put(flash, 2, 7);

        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var path = Path.Combine(d.FullName, "ESP-IDF", "Esp32RemoteAgent");
            if (File.Exists(Path.Combine(path, "flash-firmware.ps1"))) { folder.Text = path; break; }
        }
        try {
            if (File.Exists(Defaults)) {
                var values = JsonSerializer.Deserialize<string[]>(ProtectedData.Unprotect(File.ReadAllBytes(Defaults), null, DataProtectionScope.CurrentUser))!;
                password.Text = values[0];
                key.Text = values[1];
            }
        } catch { WriteLog("无法解密本机默认配置，请手动填写密码与设备密钥。"); }
        board.TextChanged += (_, _) => status.Text = Used() ? "该 BoardId 已占用" : "就绪";
        NextId();
        RefreshPorts();
        FormClosing += (_, e) => { if (busy) { e.Cancel = true; MessageBox.Show("请等待编译或烧录完成。"); } };
    }

    bool Used() => File.Exists(Path.Combine(History, "id-" + board.Text.Trim().ToUpperInvariant() + ".txt"));
    void NextId(bool advance = false)
    {
        int n = 2;
        if (advance && Regex.Match(board.Text.Trim(), @"^S3-(\d{1,8})$", RegexOptions.IgnoreCase) is { Success: true } match)
            n = int.Parse(match.Groups[1].Value) + 1;
        do { board.Text = $"S3-{n++:D4}"; } while (Used());
    }

    void Register()
    {
        var id = board.Text.Trim().ToUpperInvariant();
        if (!Regex.IsMatch(id, @"\A[A-Z0-9_-]{1,31}\z") || Used()) {
            MessageBox.Show("板号无效或已登记。");
            return;
        }
        if (MessageBox.Show(this, $"将 {id} 标记为已用？此操作不会写入设备。", "登记已有板号",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try {
            Directory.CreateDirectory(History);
            using var file = new FileStream(Path.Combine(History, $"id-{id}.txt"), FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(file);
            writer.WriteLine($"{id} {DateTimeOffset.Now:O} MANUAL");
            WriteLog($"已登记 {id}");
            NextId();
        } catch (Exception ex) { MessageBox.Show(ex.Message); }
    }

    void RefreshPorts()
    {
        var current = port.Text;
        port.Items.Clear();
        using var ports = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        if (ports != null)
            foreach (var name in ports.GetValueNames().Select(k => ports.GetValue(k) as string).OfType<string>().Distinct().Order())
                port.Items.Add(name);
        port.SelectedItem = port.Items.Contains(current) ? current : "COM9";
        if (port.SelectedIndex < 0) WriteLog("请选择实际串口。连接设备后可点击刷新串口。");
    }

    void WriteLog(string line)
    {
        if (log.TextLength > 160000) log.Text = log.Text[^80000..];
        log.AppendText(line + Environment.NewLine);
    }

    static string ResolveImage(string root)
    {
        if (File.Exists(Path.Combine(root, "Esp32RemoteAgent.bin"))) return root;
        var marker = Path.Combine(root, "publish", "last-build.txt");
        var image = File.Exists(marker) ? File.ReadAllText(marker).Trim() : Path.Combine(root, "publish", "S3-0002");
        if (!File.Exists(Path.Combine(image, "Esp32RemoteAgent.bin")))
            throw new Exception("未找到已编译的固件，请选取 build 目录或先点一次“仅编译”。");
        return image;
    }

    async void Run(bool buildOnly, bool flashOnly = false)
    {
        if (busy) return;
        try {
            string script = Path.GetFullPath(Path.Combine(folder.Text.Trim(), "flash-firmware.ps1"));
            var root = Path.GetDirectoryName(script)!;
            var image = flashOnly ? ResolveImage(root) : "";
            if (!flashOnly && !File.Exists(script)) throw new Exception("请选择含 flash-firmware.ps1 的固件源码目录。");
            var id = board.Text.Trim();
            if (!Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,31}\z")) throw new Exception("板号限 1～31 个英文字母、数字、短横线或下划线。");
            if (Used()) throw new Exception("该 BoardId 已占用，请选择其他编号。");
            if (!buildOnly && port.SelectedIndex < 0) throw new Exception("请先选择串口。");
            foreach (var (name, value, limit) in new[] {
                ("Wi-Fi 名称", ssid.Text, 32), ("Wi-Fi 密码", password.Text, 64),
                ("服务器地址", server.Text.Trim(), 63), ("设备密钥", key.Text, 95) })
                if (string.IsNullOrWhiteSpace(value) || Encoding.UTF8.GetByteCount(value) > limit || value.Any(char.IsControl))
                    throw new Exception($"{name} 不能为空、包含控制字符或超过 {limit} 字节。");
            if (Uri.CheckHostName(server.Text.Trim()) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
                throw new Exception("请输入服务器 IPv4 地址或主机名。");
            var wipe = erase.Checked && !buildOnly;
            var detail = flashOnly ? $"仅烧录，覆盖 NVS 配置\n{image}\n" : "";
            if (!buildOnly && MessageBox.Show(this,
                $"{port.Text}   /   {id}\n{detail}{(wipe ? "将擦除全部 Flash 数据并烧录。" : flashOnly ? "仅擦写固件和配置所在区域。" : "保留的 NVS 配置可能覆盖新板号及网络设置。")}\n确认继续？",
                "确认烧录", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            busy = true;
            foreach (Control control in fields.Controls)
                if (control is not Label) control.Enabled = false;
            status.Text = flashOnly ? "正在烧录…" : buildOnly ? "正在编译…" : "正在编译并烧录…";
            var temp = flashOnly ? image : @"C:\tmp\ESP32S3-" + Guid.NewGuid().ToString("N")[..12];
            WriteLog($"{id}   {status.Text}   {temp}");
            var args = new {
                Script = script, WifiSsid = ssid.Text, WifiPassword = password.Text, BoardKey = key.Text,
                ServerHost = server.Text.Trim(), BoardId = id, Port = buildOnly ? "COM9" : port.Text,
                MaxTunnels = (int)tunnels.Value, TempProjectPath = temp, BuildOnly = buildOnly, EraseFlash = wipe
            };
            const string command = """
                $ErrorActionPreference = 'Stop'
                [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
                $env:PYTHONIOENCODING = 'utf-8'
                $env:PYTHONUNBUFFERED = '1'
                try {
                    $data = ConvertFrom-Json -InputObject ([Console]::ReadLine())
                    $params = @{}
                    foreach ($item in $data.PSObject.Properties) {
                        if ($item.Name -ne 'Script') { $params[$item.Name] = $item.Value }
                    }
                    & $data.Script @params
                    if ($LASTEXITCODE -ne 0) { exit 1 }
                } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
                """;
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
                ArgumentList = { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command }
            };
            if (flashOnly) {
                info.FileName = @"C:\Espressif\python_env\idf5.3_py3.11_env\Scripts\python.exe";
                using var reader = new StreamReader(typeof(Flasher).Assembly.GetManifestResourceStream("FlashOnly.py")!);
                info.ArgumentList.Clear();
                foreach (var arg in new[] { "-I", "-u", "-X", "utf8", "-c", reader.ReadToEnd() })
                    info.ArgumentList.Add(arg);
            }
            using var process = Process.Start(info) ?? throw new Exception("无法启动烧录工具。");
            var payload = JsonSerializer.SerializeToNode(args)!;
            if (flashOnly) payload["ImageFolder"] = image;
            await process.StandardInput.WriteLineAsync(payload.ToJsonString());
            process.StandardInput.Close();
            bool confirmed = false;
            async Task Read(StreamReader stream)
            {
                while (await stream.ReadLineAsync() is { } line) {
                    if (line == "[firmware] FLASH_OK " + id) confirmed = true;
                    if (line.Length > 0) WriteLog(line.Replace(password.Text, "******").Replace(key.Text, "******"));
                }
            }
            await Task.WhenAll(Read(process.StandardOutput), Read(process.StandardError), process.WaitForExitAsync());
            if (process.ExitCode != 0 || (!flashOnly && !File.Exists(Path.Combine(temp, "build", "Esp32RemoteAgent.bin"))) || (!buildOnly && !confirmed))
                throw new Exception("操作未确认成功，请检查日志。" + (Used() ? "该编号已保留。" : ""));
            if (!buildOnly) NextId();
            status.Text = id + (buildOnly ? " 编译成功" : " 烧录成功");
            var output = flashOnly ? image : Path.Combine(temp, "build");
            WriteLog(status.Text + "   " + output);
            if (!flashOnly) {
                try {
                    Directory.CreateDirectory(Path.Combine(root, "publish"));
                    File.WriteAllText(Path.Combine(root, "publish", "last-build.txt"), output);
                } catch (Exception error) { WriteLog("无法记录构建目录，请手动选择上面的目录。" + error.Message); }
            }
        } catch (Exception ex) {
            status.Text = "操作未完成";
            WriteLog(ex.Message);
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        } finally {
            foreach (Control control in fields.Controls)
                if (control is not Label) control.Enabled = true;
            busy = false;
        }
    }
}
