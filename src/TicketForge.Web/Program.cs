using TicketForge.Infrastructure.Seeding;
using TicketForge.Web.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.AddTicketForge();

var app = builder.Build();
await DatabaseInitializer.InitialiseAsync(app.Services);
app.UseTicketForge();
await app.RunAsync();

/// <summary>Entry point; public so integration tests can host the app with WebApplicationFactory.</summary>
public partial class Program;
