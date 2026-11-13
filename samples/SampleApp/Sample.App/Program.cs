using Microsoft.Extensions.Configuration;
using Sample.App.Application;
using Sample.App.Presentation;

var configuration = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", optional: false)
    .Build();

var level = configuration["Logging:LogLevel:Default"];
var features = configuration.GetSection("Features");
var discounts = features["Discounts"];

var controller = new OrderController(OrderService.CreateDefault(configuration));
Console.WriteLine($"[{level}] discounts={discounts} → " + await controller.Post("book", 2, 10m));
