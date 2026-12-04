using System.Net;
using System;
using Application.Contracts;
using Application.Dtos.Areas;
using Application.Dtos.Common;
using AutoMapper;
using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using RestaurantOrdering.Events.Application.Contracts;

namespace Application.Services;

public class AreaService(
    RestaurantOrderingContext orderingContext,
    IEventHandlerService eventHandlerService,
    IMapper mapper
) : IAreaService
{
    public async Task<ResultDto<AreaReadDto>> CreateArea(AreaCreateDto areaCreateDto, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(areaCreateDto.Name))
            return ResultDto<AreaReadDto>.Failure("Area name is required", HttpStatusCode.BadRequest);

        if (await orderingContext.Areas.AnyAsync(a => a.Name == areaCreateDto.Name))
            return ResultDto<AreaReadDto>.Failure("Area name already exists", HttpStatusCode.Conflict);

        var newArea = mapper.Map<Area>(areaCreateDto);
        orderingContext.Areas.Add(newArea);
        await orderingContext.SaveChangesAsync();


        var areaReadDto = mapper.Map<AreaReadDto>(newArea);
        return ResultDto<AreaReadDto>.Success(areaReadDto, HttpStatusCode.Created);
    }

    public async Task<ResultDto<AreaReadDto>> GetArea(Guid id)
    {
        var area = await orderingContext
            .Areas.Include(a => a.Tables.OrderBy(t => t.SequenceNumber))
                .ThenInclude(r => r.Reservations)
            .FirstOrDefaultAsync(a => a.Id == id);

        if (area == null)
            return ResultDto<AreaReadDto>.Failure("Area not found", HttpStatusCode.NotFound);

        var areaReadDto = mapper.Map<AreaReadDto>(area);
        return ResultDto<AreaReadDto>.Success(areaReadDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<List<AreaReadDto>>> GetAreas(DateTime? date = null)
    {
        var targetDate = (date ?? RestaurantTime.Now).Date;

        var start = targetDate;
        var end = start.AddDays(1);

        var filteredAreas = await orderingContext.Areas
            .Include(a => a.Tables)
            .ThenInclude(t => t.Reservations
                .Where(r => r.ScheduledFor >= start && r.ScheduledFor < end))
            .OrderBy(a => a.SequenceNumber)
            .AsNoTracking()
            .ToListAsync();

        var filteredAreaReadDtos = mapper.Map<List<AreaReadDto>>(filteredAreas);

        return ResultDto<List<AreaReadDto>>.Success(filteredAreaReadDtos, HttpStatusCode.OK);
    }

    public async Task<ResultDto<AreaReadDto>> UpdateArea(Guid id, AreaUpdateDto areaUpdateDto)
    {
        var area = await orderingContext.Areas.FindAsync(id);
        if (area == null)
            return ResultDto<AreaReadDto>.Failure("Area not found", HttpStatusCode.NotFound);

        mapper.Map(areaUpdateDto, area);

        await orderingContext.SaveChangesAsync();

        var areaReadDto = mapper.Map<AreaReadDto>(area);
        return ResultDto<AreaReadDto>.Success(areaReadDto, HttpStatusCode.OK);
    }

    public async Task<ResultDto<bool>> DeleteArea(Guid id)
    {
        var area = await orderingContext.Areas.FindAsync(id);
        if (area == null)
            return ResultDto<bool>.Failure("Area not found", HttpStatusCode.NotFound);

        orderingContext.Areas.Remove(area);
        await orderingContext.SaveChangesAsync();

        return ResultDto<bool>.Success(true, HttpStatusCode.OK);
    }
}
