using Microsoft.AspNetCore.SignalR;
using ModernRadar.Core.Interfaces;
using ModernRadar.Core.Models;

namespace ModernRadar.Host.Hubs;

public class RadarHub : Hub
{
    private readonly IAircraftTracker _tracker;
    private readonly IFlightRouteProvider _routeProvider;
    private readonly IAircraftImageProvider _imageProvider;
    private readonly IExternalAircraftDataProvider _dataProvider;

    public RadarHub(
        IAircraftTracker tracker,
        IFlightRouteProvider routeProvider,
        IAircraftImageProvider imageProvider,
        IExternalAircraftDataProvider dataProvider)
    {
        _tracker = tracker;
        _routeProvider = routeProvider;
        _imageProvider = imageProvider;
        _dataProvider = dataProvider;
    }

    /// <summary>
    /// Fast aircraft details endpoint: enriches local SQLite metadata + flight route without blocking on online photo APIs.
    /// Returns any previously cached ImageUrls immediately; clients call GetAircraftImages(hex) concurrently for fresh photos.
    /// </summary>
    public async Task<AircraftDetailsDto?> GetAircraftDetails(string hex)
    {
        var aircraft = _tracker.GetAircraft(hex);
        if (aircraft == null) return null;

        CancellationToken ct = Context.ConnectionAborted;

        // User explicitly clicked this aircraft -> allow free ADSBDB online fallback if local SQLite missed fields
        await _dataProvider.EnrichAircraftAsync(aircraft, allowOnlineFallback: true, ct);
        _tracker.UpdateEnrichment(aircraft.Hex, tracked =>
        {
            if (!string.IsNullOrWhiteSpace(aircraft.Registration)) tracked.Registration = aircraft.Registration;
            if (!string.IsNullOrWhiteSpace(aircraft.IcaoTypeCode)) tracked.IcaoTypeCode = aircraft.IcaoTypeCode;
            if (!string.IsNullOrWhiteSpace(aircraft.Model)) tracked.Model = aircraft.Model;
            if (!string.IsNullOrWhiteSpace(aircraft.ManufacturerName)) tracked.ManufacturerName = aircraft.ManufacturerName;
            if (!string.IsNullOrWhiteSpace(aircraft.Owner)) tracked.Owner = aircraft.Owner;
            if (!string.IsNullOrWhiteSpace(aircraft.RegistrationCountry)) tracked.RegistrationCountry = aircraft.RegistrationCountry;
            if (!string.IsNullOrWhiteSpace(aircraft.CountryName)) tracked.CountryName = aircraft.CountryName;
            if (!string.IsNullOrWhiteSpace(aircraft.CountryIsoCode)) tracked.CountryIsoCode = aircraft.CountryIsoCode;
            if (!string.IsNullOrWhiteSpace(aircraft.CountryCode)) tracked.CountryCode = aircraft.CountryCode;
        });

        FlightRouteDto? route = null;
        if (!string.IsNullOrWhiteSpace(aircraft.Callsign))
        {
            route = await _routeProvider.GetRouteAsync(aircraft.Callsign, ct);
        }

        string? owner = !string.IsNullOrWhiteSpace(aircraft.Owner)
            ? aircraft.Owner
            : route?.AirlineName;

        return new AircraftDetailsDto(
            Hex: aircraft.Hex,
            Registration: aircraft.Registration,
            ModelName: aircraft.IcaoTypeCode ?? aircraft.Model,
            AircraftModelName: aircraft.Model,
            ManufacturerName: aircraft.ManufacturerName,
            Owner: owner,
            RegistrationCountry: aircraft.RegistrationCountry,
            CountryIsoCode: aircraft.CountryIsoCode,
            ImageUrl: aircraft.ImageUrl,
            ImageUrls: new List<string>(aircraft.ImageUrls),
            Country: aircraft.RegistrationCountry,
            OriginIata: route?.OriginIata,
            DestinationIata: route?.DestinationIata,
            AirlineIata: route?.AirlineIata,
            OriginCity: route?.OriginCity ?? route?.OriginName,
            DestinationCity: route?.DestinationCity ?? route?.DestinationName,
            AirlineName: route?.AirlineName,
            AirlineLogo: route?.AirlineLogo,
            Track: aircraft.Track,
            VerticalSpeed: aircraft.VerticalSpeed,
            CountryName: aircraft.CountryName ?? aircraft.RegistrationCountry,
            CountryCode: aircraft.CountryCode,
            ScheduledDeparture: null,
            EstimatedDeparture: null,
            OriginAirportName: route?.OriginName,
            DestinationAirportName: route?.DestinationName
        );
    }

    /// <summary>
    /// Non-blocking online aircraft photo lookup (Planespotters.net hex -> registration fallback).
    /// </summary>
    public async Task<List<string>> GetAircraftImages(string hex)
    {
        var aircraft = _tracker.GetAircraft(hex);
        if (aircraft == null) return new List<string>();

        CancellationToken ct = Context.ConnectionAborted;
        var images = await _imageProvider.GetImagesAsync(aircraft.Hex, aircraft.Registration, ct);
        var imageList = images.ToList();

        if (imageList.Count > 0)
        {
            _tracker.UpdateEnrichment(aircraft.Hex, tracked =>
            {
                tracked.ImageUrls = new List<string>(imageList);
                tracked.ImageUrl = imageList[0];
            });
        }

        return imageList;
    }
}
