import React from 'react';
import { TEXT_VIEW, Text } from '@veeam/components';

import { SUBTLE } from '#/views/components/styles';

/** Green, orange from 75 %, red from 90 %. */
const levelColor = (percent: number) => (percent >= 90 ? '#d92b2b' : percent >= 75 ? '#e07b00' : '#00a651');

export const Meter: React.FC<{ label: string; percent: number; detail?: string; }> = ({ label, percent, detail }) => (
    <div>
        <div style={{ display: 'flex', justifyContent: 'space-between', gap: 8 }}>
            <Text>{label}</Text>
            <Text view={TEXT_VIEW.secondary}>{detail ? `${percent} % · ${detail}` : `${percent} %`}</Text>
        </div>
        <div role='meter' aria-label={label} aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100} style={{ height: 6, borderRadius: 3, background: SUBTLE, overflow: 'hidden' }}>
            <div style={{ height: '100%', width: `${Math.min(100, percent)}%`, background: levelColor(percent) }} />
        </div>
    </div>
);

export const gib = (bytes: number) => `${(bytes / 1024 ** 3).toFixed(bytes >= 100 * 1024 ** 3 ? 0 : 1)} GiB`;
