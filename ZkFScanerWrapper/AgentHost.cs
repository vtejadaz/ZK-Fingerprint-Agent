using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Api;
using ZkFScanerWrapper.Application;
using ZkFScanerWrapper.Configuration;
using ZkFScanerWrapper.Infrastructure.Backend;
using ZkFScanerWrapper.Infrastructure.Fakes;
using ZkFScanerWrapper.Infrastructure.Zk;

namespace ZkFScanerWrapper
{
    internal static class AgentHost
    {
        /// <summary>Builds (but does not start) the host. Throws on any invalid configuration.</summary>
        public static WebApplication Build(string[] args, out int port)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args,
                ContentRootPath = AppContext.BaseDirectory   
            });

#if !DEBUG
        // Release: Development mode is forbidden, and ONLY the installed appsettings.json counts.
        // Environment variables and command-line arguments could redirect uploads to another host.
        if (builder.Environment.IsDevelopment())
            throw new InvalidOperationException("Development mode is not allowed in release builds.");

        builder.Configuration.Sources.Clear();
        builder.Configuration.AddJsonFile(
            Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false, reloadOnChange: false);
#endif

            // ---- Fail early: validate before choosing a port or building anything ----
            var agent = builder.Configuration.GetSection(AgentOptions.SectionName).Get<AgentOptions>()
            ?? new AgentOptions();
            ValidateOptions(agent);

            // ---- Logging: file only, no token, no template, no HTTP client URLs ----
            builder.Host.UseSerilog((_, logging) =>
            {
                logging
                    .MinimumLevel.Is(builder.Environment.IsDevelopment() ? LogEventLevel.Debug : LogEventLevel.Information)
                    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                    .MinimumLevel.Override("System", LogEventLevel.Warning)
                    .WriteTo.File(
                        Path.Combine(AgentPaths.LogDirectory, "agent-.log"),
                        rollingInterval: RollingInterval.Day,
                        retainedFileCountLimit: 14,
                        fileSizeLimitBytes: 10_000_000,
                        rollOnFileSizeLimit: true);
#if DEBUG
                logging.WriteTo.Console();
#endif
            });

            // ---- Options ----
            builder.Services.AddOptions<AgentOptions>()
                .BindConfiguration(AgentOptions.SectionName)
                .ValidateDataAnnotations()
                .ValidateOnStart();
            builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(10));

            // ---- Services ----
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<OriginPolicy>();
            builder.Services.AddSingleton<CaptureSessionManager>();

            // The fake scanner needs: Development environment AND an explicit Fake:Enabled switch.
            var dev = builder.Environment.IsDevelopment();
            var useFakeScanner = dev && builder.Configuration.GetValue<bool>("Fake:Enabled");
            var skipUpload = dev && builder.Configuration.GetValue<bool>("Fake:SkipUpload");

            if (useFakeScanner)
            {
                builder.Services.Configure<FakeScannerOptions>(
                    builder.Configuration.GetSection(FakeScannerOptions.SectionName));
                builder.Services.AddSingleton<IScannerFactory, FakeScannerFactory>();
                builder.Services.AddSingleton<IDeviceProbe, FakeDeviceProbe>();
            }
            else
            {
                builder.Services.AddSingleton<IScannerFactory, ZkTecoScannerFactory>();
                builder.Services.AddSingleton<IDeviceProbe, ZkDeviceProbe>();
            }

            if (skipUpload)
                builder.Services.AddSingleton<IBackendClient, FakeBackendClient>();
            else
                AddBackendClient(builder.Services);

            // ---- Kestrel: loopback only, small limits ----
            var chosenPort = PickPort(agent);
            port = chosenPort;

            builder.WebHost.ConfigureKestrel(k =>
            {
                k.AddServerHeader = false;
                k.Limits.MaxRequestBodySize = 8 * 1024;
                k.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
                k.Limits.MaxConcurrentConnections = 32;
                k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
                k.Listen(IPAddress.Loopback, chosenPort);   // 127.0.0.1 only, never 0.0.0.0
            });

            var app = builder.Build();

            // Resolve these now: a bad origin list or backend URL stops the agent at startup,
            // not at the first enrollment.
            _ = app.Services.GetRequiredService<OriginPolicy>();
            _ = app.Services.GetRequiredService<IBackendClient>();

            app.UseMiddleware<LocalApiGuardMiddleware>();   
            app.MapLocalApi();
            return app;
        }

        private static void AddBackendClient(IServiceCollection services)
        {
            services
                .AddHttpClient<IBackendClient, HttpBackendClient>(c => c.Timeout = Timeout.InfiniteTimeSpan)
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,                         // a redirect must never carry the token
                    UseCookies = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2), // DNS refresh
                    ConnectTimeout = TimeSpan.FromSeconds(10),
                    MaxResponseHeadersLength = 16,                     // KB
                    SslOptions = new SslClientAuthenticationOptions
                    {
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                    }
                    // No certificate callback, ever. Corporate TLS inspection works via the Windows store.
                })
                .SetHandlerLifetime(Timeout.InfiniteTimeSpan)   // the handler recycles itself
                .RemoveAllLoggers();                            // the factory's logging prints request URLs
        }

        /// <summary>First free port in Port..Port+N, tested with an exclusive bind on 127.0.0.1.</summary>
        private static int PickPort(AgentOptions options)
        {
            var last = Math.Min(options.Port + options.PortFallbackCount, 65535);

            for (var port = options.Port; port <= last; port++)
            {
                try
                {
                    var probe = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
                    probe.Start();
                    probe.Stop();
                    return port;
                }
                catch (SocketException) { /* taken, try the next one */ }
            }

            throw new InvalidOperationException(
                $"No free port between {options.Port} and {last}. Close the program using them.");
        }

        /// <summary>Validates the options object and its nested sections. Throws with all problems listed.</summary>
        private static void ValidateOptions(AgentOptions options)
        {
            var errors = new List<string>();
            ValidateObject(options, "Agent", errors);
            ValidateObject(options.Capture, "Agent:Capture", errors);
            ValidateObject(options.Upload, "Agent:Upload", errors);

            if (errors.Count > 0)
                throw new InvalidOperationException("Invalid agent configuration: " + string.Join(" ", errors));
        }

        private static void ValidateObject(object instance, string path, List<string> errors)
        {
            var results = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
            var context = new System.ComponentModel.DataAnnotations.ValidationContext(instance);

            // validateAllProperties: true, otherwise only [Required] is checked and [Range] is skipped.
            System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
                instance, context, results, validateAllProperties: true);

            errors.AddRange(results.Select(r => $"{path}: {r.ErrorMessage}"));
        }
    }
}
