// What is measured about a beatmap and how it is shown: the indicators in display order, their groups,
// the radar's axes, and how a value is written. The same as the C# engine's Indicator.cs and
// MapProfile.cs, where each indicator is defined; the colours are the overlay panel's (SkillPanel.cs).

import { fixed } from './numbers.js';

export const groups = [
    { key: 'Aim', name: 'Aim', colour: '#3987E5' },
    { key: 'Tapping', name: 'Tapping · stamina', colour: '#D95926' },
    { key: 'Sliders', name: 'Sliders', colour: '#D55181' },
    { key: 'Reading', name: 'Reading', colour: '#199E70' },
];

// "percent": a share, shown as a percentage. "D" in a unit is one circle diameter.
export const indicators = [
    { key: 'NarrowFastJumps', name: 'Narrow fast jumps', group: 'Aim', decimals: 0, percent: true },
    { key: 'UnusualAngles', name: 'Unusual angles', group: 'Aim', decimals: 0, percent: true },
    { key: 'SpacingChanges', name: 'Spacing changes', group: 'Aim', decimals: 0, percent: true },
    { key: 'AngleChanges', name: 'Angle changes', group: 'Aim', decimals: 0, percent: true },
    { key: 'CursorSpeed', name: 'Cursor speed', group: 'Aim', decimals: 0, unit: ' D/s' },
    { key: 'SpacedStreams', name: 'Spaced streams', group: 'Aim', decimals: 0, percent: true },
    { key: 'RhythmChanges', name: 'Rhythm changes', group: 'Tapping', decimals: 1, optionalDecimals: true, unit: '/s' },
    { key: 'LongestRun', name: 'Longest run', group: 'Tapping', decimals: 1, unit: ' s' },
    { key: 'TapRate', name: 'Tap rate', group: 'Tapping', decimals: 1, optionalDecimals: true, unit: '/s' },
    { key: 'ObjectCount', name: 'Objects', group: 'Tapping', decimals: 0 },
    { key: 'SliderSpeed', name: 'Slider speed', group: 'Sliders', decimals: 0, unit: ' D/s' },
    { key: 'SliderTravel', name: 'Slider travel', group: 'Sliders', decimals: 1, unit: ' D/s' },
    { key: 'SliderSpeedChanges', name: 'Speed changes', group: 'Sliders', decimals: 0, percent: true },
    { key: 'KickSliders', name: 'Kick sliders', group: 'Sliders', decimals: 0, percent: true },
    { key: 'Overlaps', name: 'Overlaps', group: 'Reading', decimals: 0, percent: true },
    { key: 'OnScreen', name: 'On screen', group: 'Reading', decimals: 1 },
];

// The eight axes of the radar, ordered so that neighbours are related. Where two indicators measure
// sides of the same thing they share an axis, which shows whichever of them the map has more of.
export const axes = [
    { name: 'Narrow', indicators: ['NarrowFastJumps'] },
    { name: 'Angles', indicators: ['UnusualAngles'] },
    { name: 'Control', indicators: ['SpacingChanges', 'AngleChanges'] },
    { name: 'Sliders', indicators: ['SliderSpeed'] },
    { name: 'Overlaps', indicators: ['Overlaps'] },
    { name: 'Rhythm', indicators: ['RhythmChanges'] },
    { name: 'Stamina', indicators: ['LongestRun', 'ObjectCount'] },
    { name: 'Spacing', indicators: ['CursorSpeed', 'SpacedStreams'] },
];

/** The value with its unit, as shown to the player. */
export function format(indicator, value) {
    return fixed(indicator.percent ? value * 100 : value, indicator.decimals, indicator.optionalDecimals) + (indicator.percent ? '%' : (indicator.unit ?? ''));
}

/** A star rating the way the game writes it: cut off after two decimals, not rounded. */
export function writeStarRating(starRating) {
    return fixed(Math.floor(starRating * 100) / 100, 2);
}
