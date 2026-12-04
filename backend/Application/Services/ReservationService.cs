using System.Net;
using Application.Contracts;
using Application.Dtos.Common;
using Application.Dtos.Reservations;
using AutoMapper;
using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using RestaurantOrdering.Events.Application.Contracts;
using RestaurantOrdering.Events.Domain.Reservations;

namespace Application.Services;

public class ReservationService(
    RestaurantOrderingContext orderingContext,
    IEventHandlerService eventHandlerService,
    IMapper mapper
) : IReservationService
{
    public async Task<ResultDto<ReservationReadDto>> CreateReservation(
        ReservationCreateDto reservationCreate
    )
    {

        if (reservationCreate.TableId.HasValue)
        {
            var tableId = reservationCreate.TableId.Value;

            var table = await orderingContext.Tables
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == tableId);

            if (table == null || table.IsDeleted)
            {
                return ResultDto<ReservationReadDto>.Failure(
                    "Table not found.",
                    HttpStatusCode.NotFound
                );
            }

            var scheduledFor = reservationCreate.ScheduledFor!.Value;

            if (await HasTableConflictAsync(tableId, scheduledFor, exceptReservationId: null))
            {
                return ResultDto<ReservationReadDto>.Failure(
                    "This table is already reserved for the selected time.",
                    HttpStatusCode.Conflict
                );
            }
        }

        var reservation = mapper.Map<Reservation>(reservationCreate);

        // if a table id is provided, treat the reservation as assigned by setting TableId
        if (reservationCreate.TableId.HasValue)
        {
            reservation.TableId = reservationCreate.TableId.Value;
        }

        await orderingContext.Reservations.AddAsync(reservation);
        await orderingContext.SaveChangesAsync();

        var createdReservation = mapper.Map<ReservationReadDto>(reservation);

        var reservationCreatedEvent = mapper.Map<ReservationCreatedEvent>(reservation);
        await eventHandlerService.HandleEventAsync(reservationCreatedEvent);

        // Optional: fire assignment event too, for consistency with AssignReservationToTable
        if (reservation.TableId.HasValue)
        {
            var tableAssignedEvent = mapper.Map<TableAssignedToReservationEvent>(
                (reservation, reservation.TableId.Value)
            );
            await eventHandlerService.HandleEventAsync(tableAssignedEvent);
        }

        return ResultDto<ReservationReadDto>.Success(
            createdReservation,
            HttpStatusCode.Created
        );
    }

    public async Task<ResultDto<ReservationReadDto>> GetReservation(Guid id)
    {
        var reservation = await orderingContext
            .Reservations.Include(r => r.Table)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (reservation == null)
            return ResultDto<ReservationReadDto>.Failure(
                "Reservation not found.",
                HttpStatusCode.NotFound
            );

        var reservationDto = mapper.Map<ReservationReadDto>(reservation);

        return ResultDto<ReservationReadDto>.Success(reservationDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<List<ReservationReadDto>>> GetReservationsByDate(DateTime date)
    {
        var start = date.Date;
        var end = start.AddDays(1);

        var reservations = await orderingContext.Reservations
            .Where(r => r.ScheduledFor >= start && r.ScheduledFor < end)
            .Include(r => r.Table)
            .AsNoTracking()
            .ToListAsync();

        var reservationDtos = mapper.Map<List<ReservationReadDto>>(reservations);

        return ResultDto<List<ReservationReadDto>>.Success(reservationDtos, HttpStatusCode.OK);
    }

    public async Task<ResultDto<ReservationReadDto>> AssignReservationToTable(Guid id, Guid tableId)
    {
        var reservation = await orderingContext.Reservations.FirstOrDefaultAsync(r =>
            r.Id == id
        );

        if (reservation == null)
            return ResultDto<ReservationReadDto>.Failure(
                "Reservation not found.",
                HttpStatusCode.NotFound
            );

        var table = await orderingContext.Tables.FirstOrDefaultAsync(t => t.Id == tableId);

        if (table == null)
            return ResultDto<ReservationReadDto>.Failure(
                "Table not found.",
                HttpStatusCode.NotFound
            );

        if (await HasTableConflictAsync(tableId, reservation.ScheduledFor, reservation.Id))
            return ResultDto<ReservationReadDto>.Failure(
                "This table is already reserved for the selected time.",
                HttpStatusCode.Conflict
            );

        reservation.TableId = tableId;

        await orderingContext.SaveChangesAsync();

        var tableAssignedEvent = mapper.Map<TableAssignedToReservationEvent>(
            (reservation, tableId)
        );
        await eventHandlerService.HandleEventAsync(tableAssignedEvent);

        var updatedReservationDto = mapper.Map<ReservationReadDto>(reservation);

        return ResultDto<ReservationReadDto>.Success(updatedReservationDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<ReservationReadDto>> UpdateReservation(
        Guid id,
        ReservationUpdateDto reservationUpdate
    )
    {
        var reservation = await orderingContext.Reservations.FindAsync(id);

        if (reservation == null)
            return ResultDto<ReservationReadDto>.Failure(
                "Reservation not found.",
                HttpStatusCode.NotFound
            );

        mapper.Map(reservationUpdate, reservation);

        if (
            reservation.TableId.HasValue
            && await HasTableConflictAsync(
                reservation.TableId.Value,
                reservation.ScheduledFor,
                reservation.Id
            )
        )
            return ResultDto<ReservationReadDto>.Failure(
                "This table is already reserved for the selected time.",
                HttpStatusCode.Conflict
            );

        await orderingContext.SaveChangesAsync();

        var updatedReservationDto = mapper.Map<ReservationReadDto>(reservation);

        var reservationUpdatedEvent = mapper.Map<ReservationUpdatedEvent>(reservation);
        await eventHandlerService.HandleEventAsync(reservationUpdatedEvent);

        return ResultDto<ReservationReadDto>.Success(updatedReservationDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<bool>> DeleteReservation(Guid id)
    {
        var reservation = await orderingContext.Reservations.FirstOrDefaultAsync(r =>
            r.Id == id
        );

        if (reservation == null)
            return ResultDto<bool>.Failure("Reservation not found.", HttpStatusCode.NotFound);

        orderingContext.Reservations.Remove(reservation);
        await orderingContext.SaveChangesAsync();

        var reservationDeletedEvent = mapper.Map<ReservationDeletedEvent>(reservation);
        await eventHandlerService.HandleEventAsync(reservationDeletedEvent);

        return ResultDto<bool>.Success(true, HttpStatusCode.NoContent);
    }

    /// <summary>How long a table stays booked for one reservation.</summary>
    public static readonly TimeSpan ReservationSlot = TimeSpan.FromHours(2);

    /// <summary>Two reservations on one table conflict when they start less than one slot apart.</summary>
    private Task<bool> HasTableConflictAsync(
        Guid tableId,
        DateTime scheduledFor,
        Guid? exceptReservationId
    )
    {
        var from = scheduledFor - ReservationSlot;
        var to = scheduledFor + ReservationSlot;

        return orderingContext
            .Reservations.AsNoTracking()
            .AnyAsync(r =>
                r.TableId == tableId
                && r.Id != exceptReservationId
                && r.ScheduledFor > from
                && r.ScheduledFor < to
            );
    }
}
