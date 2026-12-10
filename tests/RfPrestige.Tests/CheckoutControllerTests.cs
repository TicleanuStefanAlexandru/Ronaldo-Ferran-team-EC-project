using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using RfPrestige.Web.Controllers;
using RfPrestige.Web.Data;
using RfPrestige.Web.Models.Entities;
using RfPrestige.Web.Models.ViewModels;
using RfPrestige.Web.Services;

namespace RfPrestige.Tests;

public class CheckoutControllerTests
{
    private class ConcurrencyConflictDbContext : AppDbContext
    {
        public ConcurrencyConflictDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            throw new DbUpdateConcurrencyException("Simulated concurrency conflict.");
        }
    }

    private static AppDbContext CreateInMemoryContext(string? dbName = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: dbName ?? Guid.NewGuid().ToString())
            .Options;
        return new AppDbContext(options);
    }

    private static Mock<UserManager<ApplicationUser>> CreateMockUserManager(ApplicationUser user)
    {
        var store = new Mock<IUserStore<ApplicationUser>>();
        var userManager = new Mock<UserManager<ApplicationUser>>(
            store.Object, null!, null!, null!, null!, null!, null!, null!, null!);

        userManager.Setup(m => m.GetUserAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(user);

        return userManager;
    }

    private static CartService CreateCartServiceWithItems(AppDbContext context, IEnumerable<string> vins, int deliveryOption = 1)
    {
        var store = new Dictionary<string, byte[]>();
        var sessionMock = new Mock<ISession>();
        sessionMock.Setup(s => s.Set(It.IsAny<string>(), It.IsAny<byte[]>()))
            .Callback<string, byte[]>((k, v) => store[k] = v);
        sessionMock.Setup(s => s.TryGetValue(It.IsAny<string>(), out It.Ref<byte[]?>.IsAny))
            .Returns((string k, out byte[]? v) =>
            {
                var ok = store.TryGetValue(k, out var val);
                v = val;
                return ok;
            });
        sessionMock.Setup(s => s.Remove(It.IsAny<string>()))
            .Callback<string>(k => store.Remove(k));

        var httpContextMock = new Mock<HttpContext>();
        httpContextMock.Setup(c => c.Session).Returns(sessionMock.Object);

        var accessorMock = new Mock<IHttpContextAccessor>();
        accessorMock.Setup(a => a.HttpContext).Returns(httpContextMock.Object);

        var cartService = new CartService(accessorMock.Object, context);
        foreach (var vin in vins)
        {
            cartService.AddToCart(vin);
        }
        cartService.UpdateDeliveryOption(deliveryOption);
        return cartService;
    }

    private static CheckoutController CreateController(
        AppDbContext context,
        CartService cartService,
        ApplicationUser user)
    {
        var userManager = CreateMockUserManager(user);
        var configMock = new Mock<IConfiguration>();
        configMock.Setup(c => c["Stripe:SecretKey"]).Returns("sk_test_placeholder");

        var controller = new CheckoutController(context, cartService, userManager.Object, configMock.Object);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, user.Id)
                }, "TestAuth"))
            }
        };
        controller.TempData = new TempDataDictionary(controller.HttpContext, Mock.Of<ITempDataProvider>());
        return controller;
    }

    [Fact]
    public async Task ProcessCheckout_WhenVehicleIsUnavailable_ShouldRejectOrderWithModelError()
    {
        using var context = CreateInMemoryContext();
        var user = new ApplicationUser { Id = "user-1", FirstName = "Alex", LastName = "Popescu" };
        context.Cars.Add(new Car
        {
            Vin = "WP0ZZZ99ZPS291047",
            Make = "Porsche",
            Model = "911 GT3",
            Year = 2023,
            Price = 215000m,
            StockQuantity = 0,
            IsAvailable = false
        });
        await context.SaveChangesAsync();

        var cartService = CreateCartServiceWithItems(context, new[] { "WP0ZZZ99ZPS291047" }, deliveryOption: 0);
        var controller = CreateController(context, cartService, user);

        var result = await controller.ProcessCheckout(new CheckoutInputModel
        {
            RecipientName = "Alex Popescu",
            DeliveryOption = 0
        });

        var viewResult = Assert.IsType<ViewResult>(result);
        Assert.Equal("Index", viewResult.ViewName);
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(context.Orders);
    }

    [Fact]
    public async Task ProcessCheckout_WithExistingSavedAddress_ShouldLinkWithoutDuplicatingAddress()
    {
        using var context = CreateInMemoryContext();
        var user = new ApplicationUser { Id = "user-1", FirstName = "Alex", LastName = "Popescu" };
        var savedAddress = new Address
        {
            UserId = user.Id,
            Street = "Calea Victoriei 100",
            City = "Bucharest",
            County = "Sector 1",
            PostalCode = "010071",
            Country = "Romania",
            IsDefault = true
        };
        context.Addresses.Add(savedAddress);
        context.Cars.Add(new Car
        {
            Vin = "WP0ZZZ99ZPS291047",
            Make = "Porsche",
            Model = "911 GT3",
            Year = 2023,
            Price = 215000m,
            StockQuantity = 1,
            IsAvailable = true
        });
        await context.SaveChangesAsync();

        var cartService = CreateCartServiceWithItems(context, new[] { "WP0ZZZ99ZPS291047" }, deliveryOption: 1);
        var controller = CreateController(context, cartService, user);

        var result = await controller.ProcessCheckout(new CheckoutInputModel
        {
            RecipientName = "Alex Popescu",
            DeliveryOption = 1,
            SelectedAddressId = savedAddress.Id
        });

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("StripeMock", redirect.ActionName);
        Assert.Single(context.Addresses);
        var order = await context.Orders.SingleAsync();
        Assert.Equal(savedAddress.Id, order.ShippingAddressId);
        Assert.Equal(215490m, order.TotalAmount);
    }

    [Fact]
    public async Task ProcessCheckout_WithNewAddress_ShouldCreateAndLinkAddressToOrder()
    {
        using var context = CreateInMemoryContext();
        var user = new ApplicationUser { Id = "user-1", FirstName = "Alex", LastName = "Popescu" };
        context.Cars.Add(new Car
        {
            Vin = "WP0ZZZ99ZPS291047",
            Make = "Porsche",
            Model = "911 GT3",
            Year = 2023,
            Price = 215000m,
            StockQuantity = 1,
            IsAvailable = true
        });
        await context.SaveChangesAsync();

        var cartService = CreateCartServiceWithItems(context, new[] { "WP0ZZZ99ZPS291047" }, deliveryOption: 1);
        var controller = CreateController(context, cartService, user);

        var result = await controller.ProcessCheckout(new CheckoutInputModel
        {
            RecipientName = "Alex Popescu",
            DeliveryOption = 1,
            Street = "Bulevardul Aviatorilor 42",
            City = "Bucharest",
            County = "Sector 1",
            PostalCode = "011862",
            Country = "Romania"
        });

        Assert.IsType<RedirectToActionResult>(result);
        var address = await context.Addresses.SingleAsync();
        Assert.Equal("Bulevardul Aviatorilor 42", address.Street);
        var order = await context.Orders.SingleAsync();
        Assert.Equal(address.Id, order.ShippingAddressId);
    }

    [Fact]
    public async Task ConfirmMockPayment_ShouldLockStockToZeroMarkUnavailableAndClearCart()
    {
        using var context = CreateInMemoryContext();
        var user = new ApplicationUser { Id = "user-1", FirstName = "Alex", LastName = "Popescu" };
        var car = new Car
        {
            Vin = "WP0ZZZ99ZPS291047",
            Make = "Porsche",
            Model = "911 GT3",
            Year = 2023,
            Price = 215000m,
            StockQuantity = 1,
            IsAvailable = true
        };
        var order = new Order
        {
            UserId = user.Id,
            TotalAmount = 215000m,
            Status = OrderStatus.Pending,
            DeliveryOption = 0,
            Items = new List<OrderItem>
            {
                new() { CarVin = car.Vin, UnitPrice = 215000m }
            }
        };
        context.Cars.Add(car);
        context.Orders.Add(order);
        await context.SaveChangesAsync();

        var cartService = CreateCartServiceWithItems(context, new[] { car.Vin }, deliveryOption: 0);
        var controller = CreateController(context, cartService, user);

        var result = await controller.ConfirmMockPayment(order.Id);

        Assert.IsType<ViewResult>(result);
        var updatedCar = await context.Cars.SingleAsync(c => c.Vin == car.Vin);
        var updatedOrder = await context.Orders.SingleAsync(o => o.Id == order.Id);
        Assert.Equal(0, updatedCar.StockQuantity);
        Assert.False(updatedCar.IsAvailable);
        Assert.Equal(OrderStatus.Paid, updatedOrder.Status);
        Assert.Empty(cartService.GetSessionData().CarVins);
    }

    [Fact]
    public async Task ConfirmMockPayment_WhenConcurrencyConflictOccurs_ShouldHandleGracefullyAndSetTempDataError()
    {
        var dbName = Guid.NewGuid().ToString();
        var user = new ApplicationUser { Id = "user-1", FirstName = "Alex", LastName = "Popescu" };
        int orderId;

        using (var seedContext = CreateInMemoryContext(dbName))
        {
            var car = new Car
            {
                Vin = "WP0ZZZ99ZPS291047",
                Make = "Porsche",
                Model = "911 GT3",
                Year = 2023,
                Price = 215000m,
                StockQuantity = 1,
                IsAvailable = true
            };
            var order = new Order
            {
                UserId = user.Id,
                TotalAmount = 215000m,
                Status = OrderStatus.Pending,
                DeliveryOption = 0,
                Items = new List<OrderItem>
                {
                    new() { CarVin = car.Vin, UnitPrice = 215000m }
                }
            };
            seedContext.Cars.Add(car);
            seedContext.Orders.Add(order);
            await seedContext.SaveChangesAsync();
            orderId = order.Id;
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        using var conflictContext = new ConcurrencyConflictDbContext(options);

        var cartService = CreateCartServiceWithItems(conflictContext, new[] { "WP0ZZZ99ZPS291047" }, deliveryOption: 0);
        var controller = CreateController(conflictContext, cartService, user);

        var result = await controller.ConfirmMockPayment(orderId);

        var viewResult = Assert.IsType<ViewResult>(result);
        Assert.Equal("Success", viewResult.ViewName);
        Assert.Equal("A concurrency conflict occurred while updating vehicle inventory.", controller.TempData["ErrorMessage"]);
    }
}
