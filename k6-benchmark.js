import http from 'k6/http';
import { check, group, sleep } from 'k6';

/**
 * SCHRITT 3 (Extrapunkte für K6-Test):
 * Ausführung mit:
 *   k6 run k6-benchmark.js
 * Setzt voraus, dass das Backend auf http://localhost:5000 läuft.
 */
export const options = {
    vus: 1,
    iterations: 1,
    thresholds: {
        http_req_failed: ['rate<0.01'],
    },
};

const BASE_URL = __ENV.BASE_URL || 'http://localhost:5000';

export default function () {
    group('1. Status & Datenbank-Check', () => {
        const res = http.get(`${BASE_URL}/api/status`);
        check(res, {
            'Status ist 200': (r) => r.status === 200,
            'MongoDB ist verbunden': (r) => JSON.parse(r.body).mongoConnected === true,
        });
    });

    group('2. Schritt 3 + Boni: CRUD Laufzeitvergleich (100 & 1.000)', () => {
        const payload = JSON.stringify({
            scales: [100, 1000],
            includeIndexComparison: true,
            includeReferencingComparison: true,
            includeUnwindAggregation: true,
            includeJsonSchemaTests: true,
            includeCloudComparison: false,
        });

        const params = {
            headers: { 'Content-Type': 'application/json' },
            timeout: '120s',
        };

        const res = http.post(`${BASE_URL}/api/benchmark/run`, payload, params);
        check(res, {
            'Benchmark erfolgreich (HTTP 200)': (r) => r.status === 200,
            'Enthält Konsolen-Tabelle': (r) => JSON.parse(r.body).combinedAsciiOutput.includes('CREATE'),
        });

        if (res.status === 200) {
            const report = JSON.parse(res.body);
            console.log('\n' + report.combinedAsciiOutput);
        }
    });

    group('3. Bonus: $jsonSchema Violation Tests', () => {
        const res = http.post(`${BASE_URL}/api/bonus/schema-violations`, null);
        check(res, {
            'Schema-Violation Tests HTTP 200': (r) => r.status === 200,
            'Alle 4 Negativ-Tests wurden vom Validator blockiert': (r) => {
                const body = JSON.parse(r.body);
                return body.tests && body.tests.every((t) => t.wasRejectedAsExpected === true);
            },
        });
    });

    sleep(1);
}
