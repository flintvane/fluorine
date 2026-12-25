using BlazorWasmBalls;
using Fluorine;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddFluorine();          // one scheduler for the app, injected as Scheduler

await builder.Build().RunAsync();
