import { Component, OnInit, OnDestroy, Inject, PLATFORM_ID, ChangeDetectorRef } from '@angular/core';
import { CommonModule, isPlatformBrowser } from '@angular/common';
import { RadarSignalrService, Aircraft, AircraftDetailsDto } from '../../services/radar-signalr.service';
import { AircraftDetailsSidebarComponent } from '../aircraft-details-sidebar/aircraft-details-sidebar.component';
import { Subscription } from 'rxjs';
import * as L from 'leaflet';

export type MapBasemapStyle = 'dark' | 'osm-dark' | 'satellite';

interface AircraftTrailState {
  marker: L.Marker;
  polyLine: L.Polyline;
  coordinates: L.LatLng[];
  lastTrack: number | null;
  isSelected: boolean;
}

@Component({
  selector: 'app-radar-map',
  standalone: true,
  imports: [CommonModule, AircraftDetailsSidebarComponent],
  templateUrl: './radar-map.component.html',
  styleUrls: ['./radar-map.component.css'],
})
export class RadarMapComponent implements OnInit, OnDestroy {
  private map: L.Map | undefined;
  private activeBasemapLayer: L.Layer | undefined;
  private sub: Subscription | undefined;
  private aircraftState = new Map<string, AircraftTrailState>();
  private selectionRequestId = 0;

  public activeFlights: Aircraft[] = [];
  public activeCount = 0;
  public searchQuery = '';
  public activeMapStyle: MapBasemapStyle = 'dark';

  public selectedFlight: Aircraft | null = null;
  public selectedDetails: AircraftDetailsDto | null = null;
  public selectedImages: string[] = [];
  public isLoadingDetails = false;
  public isLoadingImages = false;

  private isBrowser: boolean;

  constructor(
    private signalR: RadarSignalrService,
    private cdr: ChangeDetectorRef,
    @Inject(PLATFORM_ID) platformId: Object
  ) {
    this.isBrowser = isPlatformBrowser(platformId);
  }

  ngOnInit(): void {
    if (this.isBrowser) {
      this.initMap();
      this.signalR.startConnection();

      this.sub = this.signalR.aircraft$.subscribe((data) => {
        this.activeFlights = data;
        this.activeCount = data.length;

        // Track realtime updates on the currently selected plane
        if (this.selectedFlight) {
          const previousHex = this.selectedFlight.hex;
          const previousCallsign = this.selectedFlight.callsign;
          const updated = this.activeFlights.find((a) => a.hex === previousHex) || null;
          this.selectedFlight = updated;

          if (!updated) {
            this.selectionRequestId++;
            this.selectedDetails = null;
            this.selectedImages = [];
            this.isLoadingDetails = false;
            this.isLoadingImages = false;
          } else if (updated.callsign && updated.callsign !== previousCallsign) {
            // Re-fetch route/details when MSG,1 callsign arrives after user already opened the sidebar
            void this.refreshDetailsOnly(updated.hex);
          }
        }

        this.updateMap(data);
        this.cdr.detectChanges();
      });
    }
  }

  private initMap(): void {
    // Center on Turkey airspace overview
    this.map = L.map('radar-map', {
      zoomControl: false,
    }).setView([39.0, 35.2], 6);

    this.setMapStyle('dark');
  }

  public setMapStyle(style: MapBasemapStyle): void {
    if (!this.map) return;

    if (this.activeBasemapLayer) {
      this.map.removeLayer(this.activeBasemapLayer);
    }

    const container = this.map.getContainer();
    container.classList.toggle('osm-dark-map', style === 'osm-dark');

    if (style === 'dark') {
      // Free, keyless Esri World Dark Gray Canvas + Labels Reference overlay
      const base = L.tileLayer(
        'https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Base/MapServer/tile/{z}/{y}/{x}',
        {
          attribution: 'Tiles &copy; Esri &mdash; Esri, DeLorme, NAVTEQ',
          maxZoom: 16,
        }
      );
      const labels = L.tileLayer(
        'https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Reference/MapServer/tile/{z}/{y}/{x}',
        {
          maxZoom: 16,
        }
      );
      this.activeBasemapLayer = L.layerGroup([base, labels]).addTo(this.map);
    } else if (style === 'osm-dark') {
      // Free, keyless OpenStreetMap tiles darkened via CSS filter
      this.activeBasemapLayer = L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
        attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors',
        maxZoom: 19,
      }).addTo(this.map);
    } else {
      // Free, keyless Esri World Imagery satellite basemap
      this.activeBasemapLayer = L.tileLayer(
        'https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}',
        {
          attribution: 'Tiles &copy; Esri &mdash; Source: Esri, Maxar, Earthstar Geographics',
          maxZoom: 18,
        }
      ).addTo(this.map);
    }

    this.activeMapStyle = style;
    this.cdr.detectChanges();
  }

  private createAircraftIcon(track: number | null, selected: boolean): L.DivIcon {
    const heading = track ?? 0;
    const fill = selected ? '#fbbf24' : '#00ffcc';
    const glow = selected ? 'rgba(251,191,36,0.9)' : 'rgba(0,255,204,0.8)';

    return L.divIcon({
      className: 'custom-aircraft-icon',
      html: `<div style="transform: rotate(${heading}deg); transition: transform 0.35s linear; width: 24px; height: 24px; display: flex; align-items: center; justify-content: center;">
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="${fill}" style="width: 24px; height: 24px; filter: drop-shadow(0 0 8px ${glow});">
          <path d="M21 16v-2l-8-5V3.5c0-.83-.67-1.5-1.5-1.5S10 2.67 10 3.5V9l-8 5v2l8-2.5V19l-2 1.5V22l3.5-1 3.5 1v-1.5L13 19v-5.5l8 2.5z"/>
        </svg>
      </div>`,
      iconSize: [24, 24],
      iconAnchor: [12, 12],
    });
  }

  private updateMap(aircrafts: Aircraft[]): void {
    if (!this.map) return;

    const currentHexes = new Set<string>();
    const selectedHex = this.selectedFlight?.hex ?? null;

    for (const ac of aircrafts) {
      if (ac.latitude == null || ac.longitude == null) continue;

      currentHexes.add(ac.hex);
      const pos = new L.LatLng(ac.latitude, ac.longitude);
      const isSelected = ac.hex === selectedHex;
      const existing = this.aircraftState.get(ac.hex);

      if (existing) {
        existing.marker.setLatLng(pos);
        existing.marker.setPopupContent(this.buildTooltip(ac));

        if (existing.lastTrack !== ac.track || existing.isSelected !== isSelected) {
          existing.marker.setIcon(this.createAircraftIcon(ac.track, isSelected));
          existing.lastTrack = ac.track;
          existing.isSelected = isSelected;
        }

        const lastCoord = existing.coordinates[existing.coordinates.length - 1];
        if (!lastCoord || lastCoord.lat !== pos.lat || lastCoord.lng !== pos.lng) {
          // If simulator/feed jumped > 0.5 deg (airspace wrap), reset trail instead of drawing cross-map line
          if (lastCoord && (Math.abs(lastCoord.lat - pos.lat) > 0.5 || Math.abs(lastCoord.lng - pos.lng) > 0.5)) {
            existing.coordinates = [pos];
          } else {
            existing.coordinates.push(pos);
            if (existing.coordinates.length > 50) {
              existing.coordinates.shift();
            }
          }
          existing.polyLine.setLatLngs(existing.coordinates);
        }
      } else {
        const marker = L.marker(pos, {
          icon: this.createAircraftIcon(ac.track, isSelected),
        }).addTo(this.map);

        marker.bindPopup(this.buildTooltip(ac), { className: 'radar-tooltip' });
        marker.on('click', () => {
          void this.selectAircraft(ac.hex);
        });

        const polyLine = L.polyline([pos], {
          color: '#00ffcc',
          weight: 2.5,
          opacity: 0.65,
          className: 'neon-trail',
        }).addTo(this.map);

        this.aircraftState.set(ac.hex, {
          marker,
          polyLine,
          coordinates: [pos],
          lastTrack: ac.track,
          isSelected,
        });
      }
    }

    // Remove expired aircraft markers & trails
    this.aircraftState.forEach((state, hex) => {
      if (!currentHexes.has(hex)) {
        this.map?.removeLayer(state.marker);
        this.map?.removeLayer(state.polyLine);
        this.aircraftState.delete(hex);
      }
    });
  }

  public buildTooltip(ac: Aircraft): string {
    const title = this.escapeHtml(ac.callsign || ac.hex);
    const reg = this.escapeHtml(ac.registration || 'Tracking...');
    const alt = ac.altitude ?? 0;
    const speed = ac.speed ?? 0;

    return `
      <div style="text-align:center;">
        <b>${title}</b><br>
        <span style="color:#00ffcc;">${alt} ft</span> | ${speed} kts<br>
        <small>${reg}</small>
      </div>
    `;
  }

  public escapeHtml(value: string): string {
    return value
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  public get filteredFlights(): Aircraft[] {
    const q = this.searchQuery.trim().toLowerCase();
    if (!q) return this.activeFlights;

    return this.activeFlights.filter((ac) => {
      return (
        (ac.callsign?.toLowerCase().includes(q) ?? false) ||
        ac.hex.toLowerCase().includes(q) ||
        (ac.registration?.toLowerCase().includes(q) ?? false) ||
        (ac.model?.toLowerCase().includes(q) ?? false)
      );
    });
  }

  public onSearchChange(event: Event): void {
    const target = event.target as HTMLInputElement | null;
    this.searchQuery = target?.value ?? '';
    this.cdr.detectChanges();
  }

  public clearSearch(): void {
    this.searchQuery = '';
    this.cdr.detectChanges();
  }

  public trackByHex(_index: number, ac: Aircraft): string {
    return ac.hex;
  }

  ngOnDestroy(): void {
    this.sub?.unsubscribe();
    this.map?.remove();
    this.map = undefined;
    void this.signalR.stopConnection();
  }

  public async selectAircraft(hex: string, panToAircraft = false): Promise<void> {
    const flight = this.activeFlights.find((a) => a.hex === hex) || null;
    if (!flight) return;

    const requestId = ++this.selectionRequestId;
    this.selectedFlight = flight;
    this.selectedDetails = null;
    this.selectedImages = flight.imageUrls ? [...flight.imageUrls] : [];
    this.isLoadingDetails = true;
    this.isLoadingImages = this.selectedImages.length === 0;

    if (panToAircraft && this.map && flight.latitude != null && flight.longitude != null) {
      this.map.panTo([flight.latitude, flight.longitude], { animate: true });
    }

    this.updateSelectedMarkerHighlight(hex);
    this.cdr.detectChanges();

    const detailsPromise = this.signalR.getAircraftDetails(hex).then((details) => {
      if (requestId !== this.selectionRequestId || this.selectedFlight?.hex !== hex) return;
      this.selectedDetails = details;
      if (details?.imageUrls && details.imageUrls.length > 0 && this.selectedImages.length === 0) {
        this.selectedImages = [...details.imageUrls];
      }
      this.isLoadingDetails = false;
      this.cdr.detectChanges();
    });

    const imagesPromise = this.signalR.getAircraftImages(hex).then((images) => {
      if (requestId !== this.selectionRequestId || this.selectedFlight?.hex !== hex) return;
      if (images.length > 0) {
        this.selectedImages = images;
      }
      this.isLoadingImages = false;
      this.cdr.detectChanges();
    });

    await Promise.all([detailsPromise, imagesPromise]);
  }

  private async refreshDetailsOnly(hex: string): Promise<void> {
    const requestId = this.selectionRequestId;
    const details = await this.signalR.getAircraftDetails(hex);
    if (requestId !== this.selectionRequestId || this.selectedFlight?.hex !== hex) return;
    this.selectedDetails = details;
    this.cdr.detectChanges();
  }

  public deselectAircraft(): void {
    this.selectionRequestId++;
    this.selectedFlight = null;
    this.selectedDetails = null;
    this.selectedImages = [];
    this.isLoadingDetails = false;
    this.isLoadingImages = false;
    this.updateSelectedMarkerHighlight(null);
    this.cdr.detectChanges();
  }

  private updateSelectedMarkerHighlight(selectedHex: string | null): void {
    this.aircraftState.forEach((state, hex) => {
      const shouldBeSelected = hex === selectedHex;
      if (state.isSelected !== shouldBeSelected) {
        state.marker.setIcon(this.createAircraftIcon(state.lastTrack, shouldBeSelected));
        state.isSelected = shouldBeSelected;
      }
    });
  }
}
