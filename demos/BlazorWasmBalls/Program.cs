using BlazorWasmBalls;
using Fluorine;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddFluorine();          // one scheduler for the app, injected as Scheduler
var host = builder.Build();
// For WASM we only need one scheduler. In case of a server side variant, we might 
// need a thread based default scheduler, while the circuits have their own
Scheduler.Default = host.Services.GetRequiredService<Scheduler>();

await host.RunAsync();
