//using System.Net;
//using ZkFScanerWrapper.Abstractions;
//using ZkFScanerWrapper.Api;
//using ZkFScanerWrapper.Application;
//using ZkFScanerWrapper.Configuration;
//using ZkFScanerWrapper.Infrastructure.Fakes;
//using ZkFScanerWrapper.Infrastructure.Zk;

//var builder = WebApplication.CreateBuilder(args);

//builder.Services
//    .AddOptions<AgentOptions>()
//    .BindConfiguration(AgentOptions.SectionName)
//    .ValidateDataAnnotations()
//    .ValidateOnStart();          // app refuses to start with bad config

//builder.Services.Configure<FakeScannerOptions>(builder.Configuration.GetSection(FakeScannerOptions.SectionName));
//builder.Services.AddSingleton(TimeProvider.System);
//builder.Services.AddSingleton<OriginPolicy>();
//builder.Services.AddSingleton<IScannerFactory, ZkTecoScannerFactory>();
//builder.Services.AddSingleton<IDeviceProbe, ZkDeviceProbe>();
////builder.Services.AddSingleton<IBackendClient, DemoBackend>();
//builder.Services.AddSingleton<CaptureSessionManager>();

//builder.WebHost.ConfigureKestrel(k =>
//{
//    k.AddServerHeader = false;
//    k.Limits.MaxRequestBodySize = 8 * 1024;
//    k.Listen(IPAddress.Loopback, 5199);          // 127.0.0.1 only, never 0.0.0.0
//});



//var app = builder.Build();
//_ = app.Services.GetRequiredService<OriginPolicy>();   // bad origin config stops startup

//app.UseMiddleware<LocalApiGuardMiddleware>();
//app.MapLocalApi();





//app.Run(); //"http://127.0.0.1:5199"


////sealed class DemoBackend : IBackendClient
////{
////    public Task UploadTemplateAsync(SessionId s, BearerToken t, FingerTemplate tpl,
////        DeviceInfo d, int n, CancellationToken ct)  {
////        Console.WriteLine($"UPLOAD would send: { tpl} from {d.Model}");
////        return Task.CompletedTask;
////    }
////}

using Microsoft.Extensions.Options;
using Microsoft.Extensions.Options;
using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Application;
using ZkFScanerWrapper.Configuration;
using ZkFScanerWrapper.Tray;
using WinFormsApp = System.Windows.Forms.Application;
namespace ZkFScanerWrapper;


internal static class Program
{
    [STAThread]  
    private static int Main(string[] args)
    {
        // Per-user-session single instance. Held until the process exits.
        using var mutex = new Mutex(false, @"Local\ZkAgent.SingleInstance", out var createdNew);
        if (!createdNew) return 0;

        WinFormsApp.EnableVisualStyles();
        WinFormsApp.SetCompatibleTextRenderingDefault(false);

        WebApplication? app = null;
        try
        {
            app = AgentHost.Build(args, out var port);
            app.Start();

            var backendHost = new Uri(app.Services.GetRequiredService<IOptions<AgentOptions>>().Value.BackendBaseUrl).Host;
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ZkAgent")
                .LogInformation("Agent {Version} listening on 127.0.0.1:{Port}, backend host {Host}",
                    AgentInfo.Version, port, backendHost);

            WinFormsApp.Run(new TrayApplicationContext(
                app.Services.GetRequiredService<CaptureSessionManager>(),
                app.Services.GetRequiredService<IDeviceProbe>(),
                port));

            return 0;
        }
        catch (Exception ex)
        {
            ReportStartupFailure(ex);
            return 1;
        }
        finally
        {
            if (app is not null)
            {
                // Off the UI thread, so nothing can deadlock. Cancels running sessions and frees the device.
                Task.Run(async () =>
                {
                    try { await app.StopAsync(TimeSpan.FromSeconds(10)); }
                    finally { await app.DisposeAsync(); }
                }).GetAwaiter().GetResult();
            }
        }
    }

    private static void ReportStartupFailure(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AgentPaths.LogDirectory);
            File.AppendAllText(
                Path.Combine(AgentPaths.LogDirectory, "startup-error.log"),
                $"{DateTimeOffset.Now:u} {ex.GetType().Name}: {ex.Message}{Environment.NewLine}");
        }
        catch { /* nothing more we can do */ }

        MessageBox.Show(
            $"ZK Agent could not start.\n\n{ex.Message}\n\nLogs: {AgentPaths.LogDirectory}",
            "ZK Agent", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}