using BlazorDemo;
using BlazorWasm;
using Fluorine;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddFluorine();
builder.Services.AddScoped<Person>();

await builder.Build().RunAsync();
