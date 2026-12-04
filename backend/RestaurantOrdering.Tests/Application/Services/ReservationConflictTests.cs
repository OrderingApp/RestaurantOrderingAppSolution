using System.Net;
using RestaurantOrdering.Tests.TestData;
using Application.Dtos.Reservations;
using Application.Services;
using AutoMapper;
using Domain;
using FluentAssertions;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Moq;
using RestaurantOrdering.Events.Application.Contracts;

namespace RestaurantOrdering.Tests.Application.Services;

public class ReservationConflictTests
{
    private readonly RestaurantOrderingContext _dbContext;
    private readonly Mock<IMapper> _mockMapper = new();
    private readonly ReservationService _service;
    private readonly Table _table = TableTestData.CreateCorrectTable();
    private readonly DateTime _evening = RestaurantTime.Today.AddDays(1).AddHours(19);

    public ReservationConflictTests()
    {
        _dbContext = new RestaurantOrderingContext(
            new DbContextOptionsBuilder<RestaurantOrderingContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );
        _service = new ReservationService(
            _dbContext,
            new Mock<IEventHandlerService>().Object,
            _mockMapper.Object
        );

        _dbContext.Tables.Add(_table);
        _dbContext.Reservations.Add(
            ReservationTestData.CreateReservation(scheduledFor: _evening, tableId: _table.Id)
        );
        _dbContext.SaveChanges();

        _mockMapper
            .Setup(m => m.Map<Reservation>(It.IsAny<ReservationCreateDto>()))
            .Returns((ReservationCreateDto dto) =>
                ReservationTestData.CreateReservation(scheduledFor: dto.ScheduledFor)
            );
        _mockMapper
            .Setup(m => m.Map<ReservationReadDto>(It.IsAny<Reservation>()))
            .Returns(new ReservationReadDto());
    }

    private Task<global::Application.Dtos.Common.ResultDto<ReservationReadDto>> ReserveAt(DateTime at)
    {
        var dto = ReservationTestData.CreateReservationCreateDto(scheduledFor: at);
        dto.TableId = _table.Id;
        return _service.CreateReservation(dto);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(-90)]
    public async Task OverlappingReservation_OnTheSameTable_IsAConflict(int minutesFromExisting)
    {
        var result = await ReserveAt(_evening.AddMinutes(minutesFromExisting));

        result.IsSuccess.Should().BeFalse();
        result.HttpStatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(-120)]
    public async Task Reservation_OneSlotApart_IsAllowed(int minutesFromExisting)
    {
        var result = await ReserveAt(_evening.AddMinutes(minutesFromExisting));

        result.IsSuccess.Should().BeTrue();
    }
}
