using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using Folderss.Plugins;

namespace DevHost
{
    /// <summary>
    /// 사용: DevHost.exe --zip &lt;플러그인 zip&gt; --data &lt;데이터 폴더&gt; [--plugin-data &lt;플러그인 데이터 폴더&gt;] [--folderss &lt;Folderss 저장소&gt;] [--theme &lt;이름&gt;]
    /// 테마를 주지 않으면 Folderss가 지금 쓰는 테마(%LOCALAPPDATA%\Folderss\theme.txt), 그것도 없으면 Black.
    /// Folderss 저장소의 Folderss\Themes가 있으면 본체처럼 &lt;테마&gt;.xaml + Controls.xaml을, 없으면 내장된 &lt;테마&gt;.xaml + Controls.xaml을 넣는다.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string data = null;
            try
            {
                var options = Parse(args);
                var zip = Path.GetFullPath(Required(options, "zip"));
                data = Path.GetFullPath(Required(options, "data"));
                options.TryGetValue("folderss", out var folderss);
                var theme = options.TryGetValue("theme", out var t) ? t : CurrentFolderssTheme() ?? "Black";

                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var themeNote = LoadTheme(app, folderss, ref theme);

                // 실행마다 새 폴더에 푼다(이전 실행이 잡은 DLL과 겹치지 않게)
                var pluginDir = Path.Combine(data, "extracted", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                ZipFile.ExtractToDirectory(zip, pluginDir);
                using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(pluginDir, "plugin.json"))))
                {
                    var root = manifest.RootElement;
                    var id = root.GetProperty("id").GetString();
                    var assemblyPath = Path.Combine(pluginDir, root.GetProperty("assembly").GetString());
                    var context = new PluginLoadContext(id, assemblyPath);
                    var type = context.LoadFromAssemblyPath(assemblyPath).GetType(root.GetProperty("type").GetString(), true);
                    var plugin = (IFolderssPlugin)Activator.CreateInstance(type);
                    // --plugin-data: 플러그인 데이터 폴더(대상 목록·로그·실행 폴더). 주지 않으면 <데이터 폴더>\plugin-data. scripts/dev-host.ps1은 Folderss와 같은 폴더를 준다
                    var pluginData = options.TryGetValue("plugin-data", out var pd) && !string.IsNullOrWhiteSpace(pd) ? Path.GetFullPath(pd) : Path.Combine(data, "plugin-data");
                    plugin.Initialize(new DevPluginManager(id, pluginDir, pluginData, theme));

                    var window = new Window
                    {
                        Title = root.GetProperty("name").GetString() + " " + root.GetProperty("version").GetString() + " — 플러그인 단독 실행 · " + themeNote,
                        Content = plugin.CreateView(),
                        Width = 1200,
                        Height = 800,
                        WindowStartupLocation = WindowStartupLocation.CenterScreen
                    };
                    window.SetResourceReference(Window.BackgroundProperty, "WindowBackground");
                    window.SetResourceReference(Window.ForegroundProperty, "PrimaryText");
                    window.SetResourceReference(Window.FontFamilyProperty, "AppFontFamily");
                    return app.Run(window);
                }
            }
            catch (Exception ex)
            {
                if (data != null)
                {
                    try { File.WriteAllText(Path.Combine(data, "devhost-error.log"), ex.ToString()); } catch { }
                }
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        /// <summary>본체와 같은 순서(테마 → Controls.xaml)로 넣고, 창 제목에 붙일 설명을 돌려준다.</summary>
        private static string LoadTheme(Application app, string folderss, ref string theme)
        {
            var themes = string.IsNullOrEmpty(folderss) ? null : Path.Combine(folderss, "Folderss", "Themes");
            if (themes != null && File.Exists(Path.Combine(themes, "Controls.xaml")))
            {
                if (!File.Exists(Path.Combine(themes, theme + ".xaml")))
                    theme = "Black";
                app.Resources.MergedDictionaries.Add(LoadXaml(Path.Combine(themes, theme + ".xaml")));
                app.Resources.MergedDictionaries.Add(LoadXaml(Path.Combine(themes, "Controls.xaml")));
                return "Folderss 테마 " + theme;
            }
            theme = ResolveEmbeddedTheme(theme);
            app.Resources.MergedDictionaries.Add(LoadEmbedded("Theme." + theme + ".xaml"));
            app.Resources.MergedDictionaries.Add(LoadEmbedded("Theme.Controls.xaml"));
            return "내장 테마 " + theme;
        }

        private static string ResolveEmbeddedTheme(string theme)
        {
            if (!string.IsNullOrWhiteSpace(theme) && !string.Equals(theme, "Controls", StringComparison.OrdinalIgnoreCase))
            {
                var target = "Theme." + theme.Trim() + ".xaml";
                foreach (var name in typeof(Program).Assembly.GetManifestResourceNames())
                {
                    if (string.Equals(name, target, StringComparison.OrdinalIgnoreCase))
                        return name.Substring("Theme.".Length, name.Length - "Theme.".Length - ".xaml".Length);
                }
            }
            return "Black";
        }

        private static ResourceDictionary LoadEmbedded(string resourceName)
        {
            using (var stream = typeof(Program).Assembly.GetManifestResourceStream(resourceName))
                return (ResourceDictionary)XamlReader.Load(stream);
        }

        private static ResourceDictionary LoadXaml(string path)
        {
            using (var stream = File.OpenRead(path))
                return (ResourceDictionary)XamlReader.Load(stream, new ParserContext { BaseUri = new Uri(path) });
        }

        private static string CurrentFolderssTheme()
        {
            try
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Folderss", "theme.txt");
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        private static Dictionary<string, string> Parse(string[] args)
        {
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i + 1 < args.Length; i += 2)
                options[args[i].TrimStart('-')] = args[i + 1];
            return options;
        }

        private static string Required(Dictionary<string, string> options, string name)
        {
            if (options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
                return value;
            MessageBox.Show("--" + name + " 가 필요합니다.\n사용: DevHost.exe --zip <플러그인 zip> --data <데이터 폴더> [--plugin-data <플러그인 데이터 폴더>] [--folderss <Folderss 저장소>] [--theme <이름>]", "DevHost");
            Environment.Exit(2);
            return null;
        }
    }

    /// <summary>Folderss PluginManager.PluginLoadContext와 같다: 계약은 기본 컨텍스트에서, 나머지·네이티브 DLL은 플러그인의 .deps.json으로.</summary>
    internal sealed class PluginLoadContext : AssemblyLoadContext
    {
        private static readonly string ContractName = typeof(IFolderssPlugin).Assembly.GetName().Name;
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string pluginId, string assemblyPath) : base("plugin:" + pluginId)
        {
            _resolver = new AssemblyDependencyResolver(assemblyPath);
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            if (string.Equals(assemblyName.Name, ContractName, StringComparison.OrdinalIgnoreCase))
                return null;
            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path != null ? LoadFromAssemblyPath(path) : null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path == null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }

    /// <summary>개발용 <see cref="IPluginManager"/>: 설정은 데이터 폴더의 settings.json(Folderss와 같은 평평한 문자열 사전)에 남아 다음 실행에도 쓴다.</summary>
    internal sealed class DevPluginManager : IPluginManager
    {
        private readonly Dictionary<string, string> _settings;
        private readonly string _file;
        private readonly string _theme;

        public DevPluginManager(string id, string pluginDirectory, string dataDirectory, string theme)
        {
            PluginId = id;
            PluginDirectory = pluginDirectory;
            DataDirectory = dataDirectory;
            _theme = theme;
            Directory.CreateDirectory(dataDirectory);
            _file = Path.Combine(dataDirectory, "settings.json");
            _settings = File.Exists(_file)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_file))
                : new Dictionary<string, string>();
        }

        public string PluginId { get; }
        public string PluginDirectory { get; }
        public string DataDirectory { get; }

        public string GetSetting(string key)
        {
            return _settings.TryGetValue(key, out var value) ? value : null;
        }

        public void SetSetting(string key, string value)
        {
            if (value == null)
                _settings.Remove(key);
            else
                _settings[key] = value;
            File.WriteAllText(_file, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
        }

        public IReadOnlyDictionary<string, string> GetAllSettings()
        {
            return new Dictionary<string, string>(_settings);
        }

        public IReadOnlyDictionary<string, string> GetAppSettings()
        {
            return new Dictionary<string, string> { { "theme", _theme } };
        }

        public IFolderPanel CreateFolderPanel(string path)
        {
            throw new NotSupportedException("개발용 호스트는 폴더 패널을 주지 않습니다.");
        }

        public void AddSettingsPage(IPluginSettingsPage page)
        {
        }
    }
}
