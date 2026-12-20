using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace AcPure.App;

public partial class MainWindow : Window
{
    private readonly Transactions transactions = new();
    private Installation? installation;
    private Diagnosis? diagnosis;
    private string inGame = "Pendiente";
    private bool initializingCandidates;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await Run("Buscando en las bibliotecas de Steam…", Discover);
    }

    private async Task Discover()
    {
        var candidates = await Task.Run(() => Steam.Find());
        initializingCandidates = true;
        Candidates.ItemsSource = candidates;
        Candidates.SelectedIndex = candidates.Length == 1 ? 0 : -1;
        initializingCandidates = false;
        Candidates.Visibility = candidates.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (candidates.Length == 1) await Detect(candidates[0]);
        else
        {
            GamePath.Text = candidates.Length == 0
                ? "Steam no devolvió una carpeta válida. Elige la carpeta de Assetto Corsa que contiene acs.exe."
                : "Steam devolvió varias carpetas. Selecciona la instalación que usas en Content Manager.";
            Status.Text = "Selecciona la carpeta del juego para continuar.";
        }
    }

    private async Task Detect(string root)
    {
        var candidate = Installation.ForWindows(root);
        var result = await Task.Run(() => Inspector.Read(candidate));
        if (candidate != installation || result.Profile.ToJson() != diagnosis?.Profile.ToJson())
            inGame = "Pendiente";
        installation = candidate;
        diagnosis = result;
        GamePath.Text = root;
        CspStatus.Text = "CSP · " + (!result.CspClues ? "sin señales de instalación" :
            result.Csp is null ? "versión no confirmada" : $"{result.Csp} · compilación {result.CspBuild?.ToString() ?? "sin confirmar"}");
        PureStatus.Text = $"Pure Gamma · {Describe(result.GammaFiles, result.Gamma)}   |   Pure LCS · {Describe(result.LcsFiles, result.Lcs)}";
        WeatherStatus.Text = $"Weather FX · {WeatherStatusText(result)}   |   Estilo · {result.ActiveStyle ?? "sin confirmar"}   |   Controlador · {result.Controller ?? "sin confirmar"}";
        SolStatus.Text = $"Solar/Sol · {Describe(result.SolFiles, result.SolVersion)}";
        var post = result.Profile.Visual.TryGetValue("Postprocesado", out decimal enabled)
            ? enabled == 1 ? "activo" : "desactivado" : "sin confirmar";
        FilterStatus.Text = $"Filtro PP · {result.FilterLocal ?? "sin confirmar"} · postprocesado {post}" +
            (result.FilterLocal is not null && !result.FilterExists ? " · archivo no localizado" : "");
        VisualStatus.Text = string.Join(Environment.NewLine, result.Profile.Visual.Select(pair => $"{pair.Key} · {pair.Value}"));
        UpdateGameStatus();
        Status.Text = "Diagnóstico de solo lectura completado.";
    }

    private static string Describe(bool evidence, string? version) =>
        version ?? (evidence ? "versión no confirmada" : "sin señales confirmadas");

    private static string WeatherStatusText(Diagnosis result) => !result.WeatherFiles
        ? "archivos sin confirmar" : result.WeatherEnabled switch { true => "activo", false => "desactivado", _ => "ajuste sin confirmar" };

    private void UpdateGameStatus() => GameStatus.Text = "Comprobación dentro del juego · " + inGame;

    private async void ScanClick(object sender, RoutedEventArgs e) =>
        await Run("Leyendo archivos de Assetto Corsa…", () => installation is { } current ? Detect(current.GameRoot) : Discover());

    private async void FolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Selecciona la carpeta de Assetto Corsa que contiene acs.exe" };
        if (picker.ShowDialog(this) == true)
            await Run("Validando la carpeta elegida…", () => Detect(picker.FolderName));
    }

    private async void CandidateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initializingCandidates && Candidates.SelectedItem is string path)
            await Run("Leyendo la biblioteca elegida…", () => Detect(path));
    }

    private async void CspClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is not { } current || PickZip("ZIP oficial de CSP público") is not { } zip) return;
        await Run("Comprobando el ZIP y preparando la vista previa…", async () =>
            await ShowPlan(await Task.Run(() => Packages.WithStandardWeather(Packages.PlanCsp(current, zip)))));
    }

    private async void DownloadCspClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is not { } current) return;
        await Run("Comprobando la instalación antes de la descarga…", async () =>
        {
            var installed = await Task.Run(() => Inspector.Read(current));
            if (installed.CspClues || installed.GammaFiles || installed.LcsFiles || installed.SolFiles)
            {
                Status.Text = "Se conserva la instalación existente. Revisa tu perfil o el clima en Content Manager.";
                return;
            }
            using var media = new PackageMedia();
            Status.Text = "Descargando CSP oficial desde AC Stuff…";
            var progress = new Progress<int>(percent => Status.Text = $"Descargando CSP oficial · {percent} %");
            var zip = await PublicDownload.GetCsp(media, progress);
            Status.Text = "Verificando los archivos y preparando la vista previa…";
            await ShowPlan(await Task.Run(() => Packages.WithStandardWeather(Packages.PlanCsp(current, zip))));
        });
    }

    private async void SetupProfileClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is not { } current) return;
        var profilePath = Path.Combine(AppContext.BaseDirectory, "AC-Pure-perfil.json");
        if (!File.Exists(profilePath))
        {
            var picker = new OpenFileDialog { Title = "Abrir perfil portable", Filter = "Perfil JSON|*.json" };
            if (picker.ShowDialog(this) != true) return;
            profilePath = picker.FileName;
        }
        await Run("Comprobando qué componentes del perfil están disponibles…", () =>
            PrepareProfile(current, PortableProfile.Load(profilePath), Path.GetDirectoryName(profilePath)!));
    }

    private async void SaveBrunoClick(object sender, RoutedEventArgs e)
    {
        await Run("Abriendo el perfil incluido de BRUNO…", () =>
        {
            Save("Config-de-BRUNO.json", ReadBruno().ToJson());
            return Task.CompletedTask;
        });
    }

    private async void SetupBrunoClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is not { } current) return;
        await Run("Comprobando qué componentes de la config de BRUNO están disponibles…", () =>
            PrepareProfile(current, ReadBruno(), AppContext.BaseDirectory));
    }

    private static PortableProfile ReadBruno()
    {
        using var source = typeof(MainWindow).Assembly.GetManifestResourceStream("AcPure.ConfigDeBruno.json")
            ?? throw new InvalidDataException("El EXE no contiene el perfil de BRUNO.");
        using var content = new MemoryStream();
        source.CopyTo(content);
        return PortableProfile.Parse(content.ToArray());
    }

    private async Task PrepareProfile(Installation current, PortableProfile profile, string profileFolder)
    {
        var installed = await Task.Run(() => Inspector.Read(current));
        if (profile.Style == "Gamma" && profile.Gamma == "3.21" &&
            profile.Csp == LocalPure.CspVersion && profile.CspBuild == LocalPure.CspBuild &&
            await Task.Run(() => LocalPure.Supports(current, installed)))
        {
            Status.Text = "Buscando Pure 3.21 Highres autorizado junto al EXE y en Descargas…";
            string[] folders = [AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Paquetes"),
                Path.Combine(profileFolder, "Paquetes"), profileFolder,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")];
            var zip = await Task.Run(() => LocalPure.Find(folders));
            if (zip is null) zip = PickZip("Selecciona el ZIP local autorizado de Pure 3.21 Highres");
            if (zip is not null)
            {
                using var stage = new PackageMedia();
                Status.Text = "Extrayendo y verificando Pure en una carpeta temporal…";
                await ShowPlan(await Task.Run(() => LocalPure.Prepare(current, profile, zip, stage)));
                return;
            }
        }
        await ShowPlan(await Task.Run(() => profile.Compare(current)));
    }

    private async void PureClick(object sender, RoutedEventArgs e)
    {
        if (PickZip("ZIP oficial de Pure de Peter Boese") is not { } zip) return;
        await Run("Leyendo el paquete de Pure. Un ZIP grande puede tardar unos segundos…", async () =>
        {
            var notes = await Task.Run(() => Packages.ReviewPure(zip));
            new ReviewWindow("Pure · instalación guiada", notes, [], null) { Owner = this }.ShowDialog();
            Status.Text = "Revisión del ZIP completada. Consulta Guía y prueba.";
        });
    }

    private async void OtherCspClick(object sender, RoutedEventArgs e)
    {
        if (PickZip("ZIP de CSP de AC Stuff o x4fab") is not { } zip) return;
        await Run("Leyendo el contenido del ZIP de CSP…", async () =>
        {
            var notes = await Task.Run(() => Packages.ReviewOtherCsp(zip));
            new ReviewWindow("CSP · instalación guiada", notes, [], null) { Owner = this }.ShowDialog();
            Status.Text = "Revisión del ZIP completada. Consulta Guía y prueba.";
        });
    }

    private async void ImportProfileClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is not { } current) return;
        var picker = new OpenFileDialog { Title = "Abrir perfil portable", Filter = "Perfil JSON|*.json" };
        if (picker.ShowDialog(this) != true) return;
        await Run("Comparando el perfil con esta instalación…", async () =>
            await ShowPlan(await Task.Run(() => PortableProfile.Load(picker.FileName).Compare(current))));
    }

    private async Task ShowPlan(Plan plan)
    {
        var review = new ReviewWindow(plan.Title, plan.Notes, plan.Files, plan.Files.Count == 0 ? null : "Aplicar cambios") { Owner = this };
        if (review.ShowDialog() != true)
        {
            Status.Text = plan.Files.Count == 0 ? "Revisión completada. No hay archivos para cambiar." : "Cambios cancelados.";
            return;
        }
        Status.Text = "Preparando el respaldo y aplicando el plan…";
        await Task.Run(() => transactions.Apply(plan));
        inGame = "Pendiente";
        await Detect(plan.Installation.GameRoot);
        Status.Text = $"Se aplicó el plan a {plan.Files.Count} archivos. Comprueba el resultado dentro del juego.";
    }

    private async void RestoreClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is not { } current) return;
        await Run("Buscando respaldos…", async () =>
        {
            var points = await Task.Run(() => transactions.Available(current));
            if (points.Count == 0)
            {
                Status.Text = "No hay respaldos de AC Pure Setup para esta carpeta.";
                return;
            }
            var chooser = new RestoreWindow(points) { Owner = this };
            if (chooser.ShowDialog() != true || chooser.Point is not { } point)
            {
                Status.Text = "Restauración cancelada.";
                return;
            }
            var preview = await Task.Run(() => transactions.PreviewRestore(current, point.Id));
            var review = new ReviewWindow("Revisar restauración",
                ["Cierra Assetto Corsa y Content Manager antes de continuar.",
                 "Los archivos editados después y los que no estén accesibles se conservan."], preview,
                "Confirmar restauración") { Owner = this };
            if (review.ShowDialog() != true)
            {
                Status.Text = "Restauración cancelada.";
                return;
            }
            var result = await Task.Run(() => transactions.Restore(current, point.Id));
            inGame = "Pendiente";
            await Detect(current.GameRoot);
            if (result.Conflicts.Count > 0)
                new ReviewWindow("Archivos conservados", ["Se conservaron los archivos de esta lista."], result.Conflicts, null)
                    { Owner = this }.ShowDialog();
            Status.Text = $"Archivos restaurados o retirados · {result.Restored}. Archivos conservados · {result.Conflicts.Count}.";
        });
    }

    private async void ExportProfileClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is not { } current) return;
        await Run("Actualizando los ajustes del perfil…", async () =>
        {
            await Detect(current.GameRoot);
            Save("AC-Pure-perfil.json", diagnosis!.Profile.ToJson());
        });
    }

    private async void ReportClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is not { } current) return;
        await Run("Actualizando el diagnóstico…", async () =>
        {
            await Detect(current.GameRoot);
            Save("AC-Pure-diagnostico.json", PortableProfile.Report(diagnosis!, inGame));
        });
    }

    private void Save(string name, string json)
    {
        var dialog = new SaveFileDialog { Title = $"Guardar {name}", FileName = name, Filter = "Archivo JSON|*.json", AddExtension = true };
        if (dialog.ShowDialog(this) != true)
        {
            Status.Text = "Guardado cancelado.";
            return;
        }
        File.WriteAllText(dialog.FileName, json);
        Status.Text = "Archivo JSON guardado.";
    }

    private string? PickZip(string title)
    {
        var picker = new OpenFileDialog { Title = title, Filter = "Paquete ZIP|*.zip", CheckFileExists = true };
        return picker.ShowDialog(this) == true ? picker.FileName : null;
    }

    private Installation? RequireInstallation()
    {
        if (installation is null) Status.Text = "Diagnostica o elige primero la carpeta de Assetto Corsa.";
        return installation;
    }

    private void PassedClick(object sender, RoutedEventArgs e)
    {
        if (diagnosis is not { ActiveStyle: "Gamma" or "LCS", WeatherEnabled: true })
        {
            Status.Text = "Selecciona Pure en Weather FX y vuelve a diagnosticar antes de registrar la prueba.";
            return;
        }
        inGame = "Confirmado por el usuario";
        UpdateGameStatus();
        Status.Text = "Prueba de clima de Pure registrada por el usuario.";
    }

    private void FailedClick(object sender, RoutedEventArgs e)
    {
        if (RequireInstallation() is null) return;
        inGame = "El usuario informó un fallo";
        UpdateGameStatus();
        Status.Text = "Fallo registrado. Comprueba Weather Style y Weather controller en Content Manager.";
    }

    private async void LinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url }) return;
        await Run("Abriendo la página oficial…", () =>
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            Status.Text = "Página abierta en el navegador.";
            return Task.CompletedTask;
        });
    }

    private async Task Run(string message, Func<Task> work)
    {
        if (!Tabs.IsEnabled) return;
        Status.Text = message;
        Tabs.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.Wait;
        try { await work(); }
        catch (UnauthorizedAccessException)
        {
            Status.Text = "Windows no dio acceso a un archivo o carpeta. Comprueba los permisos y la ubicación.";
        }
        catch (JsonException)
        {
            Status.Text = "El archivo JSON no es válido.";
        }
        catch (System.Text.DecoderFallbackException)
        {
            Status.Text = "Un archivo de configuración tiene una codificación sin confirmar. Revisa los ajustes en Content Manager.";
        }
        catch (IOException error) when (error.InnerException is not null || error.GetType() == typeof(IOException) && error.HResult == unchecked((int)0x80131620))
        {
            Status.Text = error.Message;
        }
        catch (IOException)
        {
            Status.Text = "No se pudo leer o escribir un archivo. Comprueba si está bloqueado y vuelve a intentarlo.";
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            Status.Text = error.Message;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Status.Text = "Windows no pudo abrir el enlace.";
        }
        catch (System.Net.Http.HttpRequestException)
        {
            Status.Text = "No se pudo conectar con AC Stuff. Reintenta o usa un ZIP oficial local.";
        }
        catch (OperationCanceledException)
        {
            Status.Text = "La descarga excedió el tiempo disponible. Reintenta o usa un ZIP oficial local.";
        }
        finally
        {
            Mouse.OverrideCursor = null;
            Tabs.IsEnabled = true;
        }
    }
}
