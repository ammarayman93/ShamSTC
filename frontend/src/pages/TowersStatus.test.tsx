import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Towers from './Towers';

const api = vi.hoisted(() => ({ get: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ hasPermission: () => false, isAdmin: false }),
}));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn(() => Promise.resolve(true)) }));

// سطرُ اللوحةِ كما يردُّهُ /network/towers/board: الحالةُ قرارٌ والخبرانِ
// (everRead/stale) شاهداهُ — فلا تُقالَ كلمةٌ على الشاشةِ بلا شاهدٍ.
function boardRow(over: Record<string, unknown> = {}) {
    return {
        tower: { id: 5, name: 'برجُ المرجِ', code: 'TW-05', region: 'ريف دمشق', location: '', latitude: null, longitude: null, isActive: true },
        routerCount: 1, routersOnline: 0, apCount: 0, apsOnline: 0, radioCount: 0, radiosOnline: 0,
        cpeCount: 0, cpeOnline: 0, weakSignals: 0, linkCount: 0, linksDown: 0, activeSessions: 0,
        ipAssigned: 0, openTickets: 0, hasCoords: false, staleTelemetry: true, telemetryEverRead: false,
        status: 'Unknown',
        ...over,
    };
}

function mount(rows: unknown[]) {
    api.get.mockImplementation((url: string) => {
        if (url === '/network/towers/board') return Promise.resolve({ data: { data: rows } });
        throw new Error(`unexpected GET ${url}`);
    });
    return render(
        <MemoryRouter>
            <Towers />
        </MemoryRouter>,
    );
}

describe('Towers — اللوحةُ لا تختلقُ انقطاعاً', () => {
    beforeEach(() => {
        vi.clearAllMocks();
    });

    it('says unread, not offline, for a tower the worker never probed', async () => {
        mount([boardRow()]);

        expect(await screen.findByText('لم تُقرأ')).toBeInTheDocument();
        expect(screen.getByText('لم يقيسها العاملُ بعدُ')).toBeInTheDocument();
        expect(screen.queryByText('منقطع')).toBeNull();
        // لا الإنجليزيةَ الخامَ ولا العربيةَ الخاطئةَ: «Offline» لم يعد يظهرُ اسماً.
        expect(screen.queryByText('Offline')).toBeNull();
    });

    it('says offline only when a read itself said offline', async () => {
        mount([boardRow({ status: 'Offline', telemetryEverRead: true, staleTelemetry: false, routersOnline: 0 })]);

        expect(await screen.findByText('منقطع')).toBeInTheDocument();
        expect(screen.queryByText('لم تُقرأ')).toBeNull();
        expect(screen.queryByText('لم يقيسها العاملُ بعدُ')).toBeNull();
    });

    it('keeps a probed and live tower on the green word', async () => {
        mount([boardRow({ status: 'Online', telemetryEverRead: true, staleTelemetry: false, routersOnline: 1 })]);

        expect(await screen.findByText('حيّ')).toBeInTheDocument();
        expect(screen.queryByText('لم تُقرأ')).toBeNull();
    });

    it('does not blame the worker for a tower with no routers registered', async () => {
        mount([boardRow({ routerCount: 0 })]);

        expect(await screen.findByText('لم تُقرأ')).toBeInTheDocument();
        expect(screen.queryByText('لم يقيسها العاملُ بعدُ')).toBeNull();
    });
});
