import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, forkJoin, map } from 'rxjs';
import { HistoryFile, OverflowHistory, OverflowsFile, RainSeries, StatusFile } from './models';

/** Reads the static files published next to the app. */
@Injectable({ providedIn: 'root' })
export class DataService {
  private readonly http = inject(HttpClient);

  snapshot(): Observable<{ overflows: OverflowsFile; status: StatusFile }> {
    return forkJoin({
      overflows: this.http.get<OverflowsFile>('data/overflows.json'),
      status: this.http.get<StatusFile>('data/status.json'),
    });
  }

  history(bucket: number, overflowId: string): Observable<OverflowHistory> {
    return this.http
      .get<HistoryFile>(`data/spills/${bucket}.json`)
      .pipe(map((file) => file[overflowId] ?? { gauges: [], spills: [] }));
  }

  rain(gaugeId: string): Observable<RainSeries> {
    return this.http.get<RainSeries>(`data/rain/${encodeURIComponent(gaugeId)}.json`);
  }
}
