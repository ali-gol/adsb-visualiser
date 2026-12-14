import { SimpleChange } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { AircraftDetailsSidebarComponent } from './aircraft-details-sidebar.component';
import { Aircraft, AircraftDetailsDto } from '../../services/radar-signalr.service';

function makeAircraft(overrides: Partial<Aircraft> = {}): Aircraft {
  return {
    hex: '4B8429',
    callsign: 'PGT2816',
    altitude: 19400,
    speed: 365,
    latitude: 38.72,
    longitude: 27.38,
    track: 0,
    verticalSpeed: 0,
    lastSeen: new Date().toISOString(),
    registration: 'TC-AAI',
    model: 'Boeing 737-800',
    owner: 'Pegasus Airlines',
    countryIsoCode: 'tr',
    registrationCountry: 'Turkey',
    ...overrides,
  };
}

function makeDetails(overrides: Partial<AircraftDetailsDto> = {}): AircraftDetailsDto {
  return {
    hex: '4B8429',
    registration: 'TC-AAI',
    modelName: 'B738',
    aircraftModelName: 'Boeing 737-800',
    manufacturerName: 'Boeing',
    owner: 'Pegasus Airlines',
    registrationCountry: 'Turkey',
    countryIsoCode: 'tr',
    imageUrl: 'https://example.com/1.jpg',
    imageUrls: ['https://example.com/1.jpg', 'https://example.com/2.jpg'],
    country: 'Turkey',
    originIata: 'ADB',
    destinationIata: 'ISL',
    originCity: 'İzmir',
    destinationCity: 'Istanbul',
    airlineName: 'Pegasus Airlines',
    airlineIata: null,
    airlineLogo: 'https://pics.avs.io/200/200/PGT.png',
    track: 0,
    verticalSpeed: 0,
    countryName: 'Turkey',
    countryCode: 'TR',
    scheduledDeparture: null,
    estimatedDeparture: null,
    originAirportName: 'Adnan Menderes',
    destinationAirportName: 'Atatürk',
    ...overrides,
  };
}

describe('AircraftDetailsSidebarComponent', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [AircraftDetailsSidebarComponent],
    }).compileComponents();
  });

  it('preserves carousel index across 1-second telemetry refreshes of the same aircraft', () => {
    const fixture = TestBed.createComponent(AircraftDetailsSidebarComponent);
    const component = fixture.componentInstance;

    const ac1 = makeAircraft({ altitude: 19400 });
    component.aircraft = ac1;
    component.imageUrls = ['https://example.com/1.jpg', 'https://example.com/2.jpg'];
    component.ngOnChanges({ aircraft: new SimpleChange(null, ac1, true) });

    component.nextImage();
    expect(component.currentImageIndex).toBe(1);

    // Simulate 1-second SignalR update with a brand new object reference for the same hex
    const ac2 = makeAircraft({ altitude: 19600 });
    component.aircraft = ac2;
    component.ngOnChanges({ aircraft: new SimpleChange(ac1, ac2, false) });

    expect(component.currentImageIndex).toBe(1);

    // Switching to a different aircraft resets index back to 0
    const acOther = makeAircraft({ hex: '4BA8CC', callsign: 'THY1547' });
    component.aircraft = acOther;
    component.ngOnChanges({ aircraft: new SimpleChange(ac2, acOther, false) });

    expect(component.currentImageIndex).toBe(0);
  });

  it('filters out broken image URLs cleanly when onImageError fires', () => {
    const fixture = TestBed.createComponent(AircraftDetailsSidebarComponent);
    const component = fixture.componentInstance;

    component.imageUrls = ['https://example.com/broken.jpg', 'https://example.com/good.jpg'];
    expect(component.validImageUrls.length).toBe(2);

    component.onImageError('https://example.com/broken.jpg');
    expect(component.validImageUrls).toEqual(['https://example.com/good.jpg']);
    expect(component.currentImageIndex).toBe(0);
  });

  it('renders airlineLogo even when airlineIata is null and renders 0-degree heading', () => {
    const fixture = TestBed.createComponent(AircraftDetailsSidebarComponent);
    const component = fixture.componentInstance;

    component.aircraft = makeAircraft({ track: 0, verticalSpeed: 0 });
    component.details = makeDetails({ airlineIata: null, airlineLogo: 'https://pics.avs.io/200/200/PGT.png' });
    fixture.detectChanges();

    const html: string = fixture.nativeElement.innerHTML;
    expect(html).toContain('https://pics.avs.io/200/200/PGT.png');
    expect(html).toContain('HDG: 0°');
    expect(html).toContain('0 fpm');
  });
});
