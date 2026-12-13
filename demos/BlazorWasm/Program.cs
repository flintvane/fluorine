using BlazorWasm;
using Fluorine;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddFluorine();          // one PooledScheduler
builder.Services.AddScoped<Person>();    // gets the scheduler by injection

await builder.Build().RunAsync();
