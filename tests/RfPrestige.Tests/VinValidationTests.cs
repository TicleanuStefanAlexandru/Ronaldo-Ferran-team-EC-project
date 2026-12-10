using System.ComponentModel.DataAnnotations;
using RfPrestige.Web.Models.Entities;

namespace RfPrestige.Tests;

public class VinValidationTests
{
    private static bool ValidateCar(Car car, out List<ValidationResult> results)
    {
        var context = new ValidationContext(car);
        results = new List<ValidationResult>();
        return Validator.TryValidateObject(car, context, results, validateAllProperties: true);
    }

    [Theory]
    [InlineData("WP0ZZZ99ZPS291047")]
    [InlineData("ZFF94LHA1P0281945")]
    [InlineData("1G1YB2D37P5604812")]
    public void Car_WithValid17CharVin_ShouldPassValidation(string validVin)
    {
        var car = new Car
        {
            Vin = validVin,
            Make = "Porsche",
            Model = "911 GT3",
            Year = 2023,
            Price = 215000m
        };

        var isValid = ValidateCar(car, out var results);

        Assert.True(isValid);
        Assert.Empty(results);
    }

    [Theory]
    [InlineData("WP0ZZZ99ZPS29104")]    // 16 chars (too short)
    [InlineData("WP0ZZZ99ZPS2910478")]  // 18 chars (too long)
    [InlineData("WP0ZZZ99IPS291047")]   // Contains prohibited 'I'
    [InlineData("WP0ZZZ99OPS291047")]   // Contains prohibited 'O'
    [InlineData("WP0ZZZ99QPS291047")]   // Contains prohibited 'Q'
    [InlineData("wp0zzz99zps291047")]   // Lowercase not allowed
    [InlineData("WP0ZZZ99ZPS29104-")]   // Special char not allowed
    public void Car_WithInvalidVin_ShouldFailValidation(string invalidVin)
    {
        var car = new Car
        {
            Vin = invalidVin,
            Make = "Porsche",
            Model = "911 GT3",
            Year = 2023,
            Price = 215000m
        };

        var isValid = ValidateCar(car, out var results);

        Assert.False(isValid);
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(Car.Vin)));
    }
}
