import { PLATFORM_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { BehaviorSubject } from 'rxjs';
import { RadarMapComponent } from './radar-map.component';
import { Aircraft, AircraftDetailsDto, RadarSignalrService } from '../../services/radar-signalr.service';

class MockRadarSignalrService {
  public subject = new BehaviorSubject<Aircraft[]>([]);
  public aircraft$ = this.subject.asObservable();
  public startConnection = vi.fn();
  public stopConnection = vi.fn().mockResolvedValue(undefined);
  public getAircraftDetails = vi.fn<(hex: string) => Promise<AircraftDetailsDto | null>>();
  public getAircraftImages = vi.fn<(hex: string) => Promise<string[]>>().mockResolvedValue([]);
}

function sampleAircraft(hex: string, callsign: string | null): Aircraft {
  return {
    hex,
    callsign,
    altitude: 25000,
    speed: 420,
    latitude: 38.42,
    longitude: 27.14,
    track: 90,
    verticalSpeed: 500,
    lastSeen: new Date().toISOString(),
    registration: 'TC-AAI',
    model: 'Boeing 737-800',
  };
}

describe('RadarMapComponent', () => {
  let mockSignalr: MockRadarSignalrService;

  beforeEach(async () => {
    mockSignalr = new MockRadarSignalrService();
    await TestBed.configureTestingModule({
      imports: [RadarMapComponent],
      providers: [
        { provide: RadarSignalrService, useValue: mockSignalr },
        // Use server platform in unit tests to bypass Leaflet DOM canvas setup while testing state & security logic
        { provide: PLATFORM_ID, useValue: 'server' },
      ],
    }).compileComponents();
  });

  it('escapes HTML payloads in Leaflet tooltip to prevent XSS', () => {
    const fixture = TestBed.createComponent(RadarMapComponent);
    const component = fixture.componentInstance;

    const malicious = sampleAircraft('4B8429', '<img src=x onerror=alert(1)>');
    malicious.registration = '<script>evil()</script>';

    const html = component.buildTooltip(malicious);
    expect(html).not.toContain('<img');
    expect(html).not.toContain('<script>');
    expect(html).toContain('&lt;img src=x onerror=alert(1)&gt;');
    expect(html).toContain('&lt;script&gt;evil()&lt;/script&gt;');
  });

  it('ignores stale getAircraftDetails responses when switching aircraft rapidly', async () => {
    const fixture = TestBed.createComponent(RadarMapComponent);
    const component = fixture.componentInstance;

    const planeA = sampleAircraft('AAAAAA', 'THY100');
    const planeB = sampleAircraft('BBBBBB', 'PGT200');
    component.activeFlights = [planeA, planeB];

    let resolveA!: (val: AircraftDetailsDto | null) => void;
    let resolveB!: (val: AircraftDetailsDto | null) => void;

    mockSignalr.getAircraftDetails.mockImplementation((hex: string) => {
      return new Promise<AircraftDetailsDto | null>((resolve) => {
        if (hex === 'AAAAAA') resolveA = resolve;
        else resolveB = resolve;
      });
    });

    const pA = component.selectAircraft('AAAAAA');
    const pB = component.selectAircraft('BBBBBB');

    // Plane B responds first
    resolveB({ hex: 'BBBBBB', airlineName: 'Pegasus' } as AircraftDetailsDto);
    await pB;
    expect(component.selectedDetails?.hex).toBe('BBBBBB');

    // Stale Plane A response arrives later and must be ignored
    resolveA({ hex: 'AAAAAA', airlineName: 'Turkish Airlines' } as AircraftDetailsDto);
    await pA;
    expect(component.selectedFlight?.hex).toBe('BBBBBB');
    expect(component.selectedDetails?.hex).toBe('BBBBBB');
  });

  it('filters active flights by callsign, registration, hex, or model', () => {
    const fixture = TestBed.createComponent(RadarMapComponent);
    const component = fixture.componentInstance;

    const f1 = sampleAircraft('4B8429', 'PGT2816');
    f1.registration = 'TC-AAI';
    f1.model = 'Boeing 737-800';

    const f2 = sampleAircraft('3C6444', 'DLH1781');
    f2.registration = 'D-AIBD';
    f2.model = 'Airbus A319';

    component.activeFlights = [f1, f2];

    component.searchQuery = 'dlh';
    expect(component.filteredFlights.map((f) => f.hex)).toEqual(['3C6444']);

    component.searchQuery = 'TC-AAI';
    expect(component.filteredFlights.map((f) => f.hex)).toEqual(['4B8429']);

    component.searchQuery = 'airbus';
    expect(component.filteredFlights.map((f) => f.hex)).toEqual(['3C6444']);

    component.clearSearch();
    expect(component.filteredFlights.length).toBe(2);
  });
});
