using BlazorServer;
using Fluorine;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddFluorineServer();            // one scheduler per circuit, injected as Scheduler
builder.Services.AddSingleton<SharedState>();    // central data, its own ThreadScheduler, no circuit
builder.Services.AddSingleton<CircuitList>();    // demo only: which circuit schedulers are still alive
builder.Services.AddScoped<Visitor>();           // per-circuit state on the circuit scheduler

Reactive.UnhandledException += e => Console.WriteLine("FLUORINE EXCEPTION: " + e);

var app = builder.Build();
app.UseAntiforgery();
#if NET9_0_OR_GREATER
app.MapStaticAssets();   // serves _framework/blazor.web.js from .NET 9 on
#else
app.UseStaticFiles();    // .NET 8: static web assets, including the SDK's hot-reload module the IDE asks for
#endif
app.MapGet("/circuits", (CircuitList list) => list.Report());
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
