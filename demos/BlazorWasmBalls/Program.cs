using BlazorWasmBalls;
using Fluorine;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddFluorine();          // one scheduler for the app, injected as Scheduler
var host = builder.Build();
Scheduler.Default = host.Services.GetRequiredService<Scheduler>();
await host.RunAsync();
