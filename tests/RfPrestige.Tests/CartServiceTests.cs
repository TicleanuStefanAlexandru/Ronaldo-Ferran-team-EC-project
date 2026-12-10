using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Moq;
using RfPrestige.Web.Data;
using RfPrestige.Web.Models.Entities;
using RfPrestige.Web.Services;

namespace RfPrestige.Tests;

public class CartServiceTests
{
    private static AppDbContext CreateInMemoryContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        return new AppDbContext(options);
    }

    private static (Mock<IHttpContextAccessor> Accessor, Mock<ISession> Session, Dictionary<string, byte[]> Store) CreateMockHttpContextAccessor()
    {
        var store = new Dictionary<string, byte[]>();
        var sessionMock = new Mock<ISession>();

        sessionMock.Setup(s => s.Set(It.IsAny<string>(), It.IsAny<byte[]>()))
            .Callback<string, byte[]>((key, value) => store[key] = value);

        sessionMock.Setup(s => s.TryGetValue(It.IsAny<string>(), out It.Ref<byte[]?>.IsAny))
            .Returns((string key, out byte[]? value) =>
            {
                var found = store.TryGetValue(key, out var stored);
                value = stored;
                return found;
            });

        sessionMock.Setup(s => s.Remove(It.IsAny<string>()))
            .Callback<string>(key => store.Remove(key));

        var httpContextMock = new Mock<HttpContext>();
        httpContextMock.Setup(c => c.Session).Returns(sessionMock.Object);

        var accessorMock = new Mock<IHttpContextAccessor>();
        accessorMock.Setup(a => a.HttpContext).Returns(httpContextMock.Object);

        return (accessorMock, sessionMock, store);
    }

    [Fact]
    public void AddToCart_ShouldAddUniqueVinAndPersistToSession()
    {
        using var context = CreateInMemoryContext();
        var (accessor, _, _) = CreateMockHttpContextAccessor();
        var service = new CartService(accessor.Object, context);

        service.AddToCart("WP0ZZZ99ZPS291047");

        var sessionData = service.GetSessionData();
        Assert.Single(sessionData.CarVins);
        Assert.Contains("WP0ZZZ99ZPS291047", sessionData.CarVins);
    }

    [Fact]
    public void AddToCart_WithDuplicateVin_ShouldNotAddDuplicateEntry()
    {
        using var context = CreateInMemoryContext();
        var (accessor, _, _) = CreateMockHttpContextAccessor();
        var service = new CartService(accessor.Object, context);

        service.AddToCart("WP0ZZZ99ZPS291047");
        service.AddToCart("WP0ZZZ99ZPS291047");

        var sessionData = service.GetSessionData();
        Assert.Single(sessionData.CarVins);
    }

    [Fact]
    public void RemoveFromCart_ShouldRemoveVinFromSession()
    {
        using var context = CreateInMemoryContext();
        var (accessor, _, _) = CreateMockHttpContextAccessor();
        var service = new CartService(accessor.Object, context);

        service.AddToCart("WP0ZZZ99ZPS291047");
        service.AddToCart("ZFF94LHA1P0281945");
        service.RemoveFromCart("WP0ZZZ99ZPS291047");

        var sessionData = service.GetSessionData();
        Assert.Single(sessionData.CarVins);
        Assert.DoesNotContain("WP0ZZZ99ZPS291047", sessionData.CarVins);
        Assert.Contains("ZFF94LHA1P0281945", sessionData.CarVins);
    }

    [Fact]
    public void UpdateDeliveryOption_ShouldSwitchBetweenShowroomAndTrailer()
    {
        using var context = CreateInMemoryContext();
        var (accessor, _, _) = CreateMockHttpContextAccessor();
        var service = new CartService(accessor.Object, context);

        service.UpdateDeliveryOption(0);
        Assert.Equal(0, service.GetSessionData().DeliveryOption);

        service.UpdateDeliveryOption(1);
        Assert.Equal(1, service.GetSessionData().DeliveryOption);
    }

    [Fact]
    public void ClearCart_ShouldRemoveCartSessionKey()
    {
        using var context = CreateInMemoryContext();
        var (accessor, sessionMock, store) = CreateMockHttpContextAccessor();
        var service = new CartService(accessor.Object, context);

        service.AddToCart("WP0ZZZ99ZPS291047");
        Assert.NotEmpty(store);

        service.ClearCart();

        sessionMock.Verify(s => s.Remove("RF_PRESTIGE_CART"), Times.Once);
        Assert.Empty(service.GetSessionData().CarVins);
    }

    [Fact]
    public async Task GetCartAsync_ShouldLoadVehiclesAndComputeTotalsAndAvailability()
    {
        using var context = CreateInMemoryContext();
        context.Cars.AddRange(
            new Car
            {
                Vin = "WP0ZZZ99ZPS291047",
                Make = "Porsche",
                Model = "911 GT3",
                Year = 2023,
                Price = 215000m,
                StockQuantity = 1,
                IsAvailable = true
            },
            new Car
            {
                Vin = "ZFF94LHA1P0281945",
                Make = "Ferrari",
                Model = "296 GTB",
                Year = 2023,
                Price = 320000m,
                StockQuantity = 0,
                IsAvailable = false
            });
        await context.SaveChangesAsync();

        var (accessor, _, _) = CreateMockHttpContextAccessor();
        var service = new CartService(accessor.Object, context);
        service.AddToCart("WP0ZZZ99ZPS291047");
        service.AddToCart("ZFF94LHA1P0281945");
        service.UpdateDeliveryOption(1);

        var cart = await service.GetCartAsync();

        Assert.Equal(2, cart.Items.Count);
        Assert.True(cart.Items.First(i => i.CarVin == "WP0ZZZ99ZPS291047").IsAvailable);
        Assert.False(cart.Items.First(i => i.CarVin == "ZFF94LHA1P0281945").IsAvailable);
        Assert.Equal(535000m, cart.Subtotal);
        Assert.Equal(490m, cart.DeliveryFee);
        Assert.Equal(535490m, cart.Total);
    }
}
