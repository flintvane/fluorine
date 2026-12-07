using BlazorDemo;
using BlazorServer;
using Fluorine;
using Microsoft.AspNetCore.Components.Server.Circuits;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddFluorine();
builder.Services.AddScoped<Person>();
builder.Services.AddScoped<CircuitHandler, FluorineCircuitEvents>();

var app = builder.Build();
app.UseAntiforgery();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();
app.Run();
