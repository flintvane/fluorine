using BlazorWasm;
using Fluorine;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddFluorine();          // one scheduler for the app, injected as Scheduler
builder.Services.AddScoped<Person>();    // gets the scheduler by injection
builder.Services.AddScoped<Tags>();

await builder.Build().RunAsync();
