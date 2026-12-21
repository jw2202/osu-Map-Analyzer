(() => {
    'use strict';

    // Shows the skill panel on beatmap pages of the osu! website, where the overlay shows it in the game's
    // beatmap info: at the top of the header, right of the beatmap's texts. Only the radar to begin with;
    // under the pointer it unfolds into the whole breakdown.
    //
    // This file finds out which beatmap the page shows and draws. The numbers come from the background
    // script, which fetches the beatmap's file and analyses it.

    // CSS pixels for one unit of the panel's layout: the size the overlay has in the game at 1080p.
    const scale = 1.4;

    // The panel's layout, in the units and with the numbers of the overlay's (SkillPanel.cs).
    const panelWidth = 227;
    const collapsedHeight = 115.5;
    const transitionMilliseconds = 200;

    // More than in the game (0.6): a beatmap's cover is shown at full brightness here, and the thin lines
    // and small labels of the bare radar get lost on a bright one otherwise.
    const collapsedRadarOpacity = 0.8;
    const backingFadeShare = 0.3;

    const radarCentreX = panelWidth / 2;
    const radarCentreY = 60;
    const radarRadius = 38;
    const radarMinimum = 0.06;

    const contentLeft = 10;
    const contentWidth = panelWidth - 2 * contentLeft;
    const headerTop = 116;
    const headerHeight = 15;
    const detailsTop = 131;
    const headingHeight = 15;
    const rowHeight = 12;
    const captionHeight = 21;
    const bottomPadding = 5;

    const rowIndent = 9;
    const labelWidth = 78;
    const valueWidth = 40;
    const percentileWidth = 19;
    const trackGap = 6;
    const trackWidth = contentWidth - rowIndent - labelWidth - valueWidth - trackGap - percentileWidth;

    // What the bare radar takes up of the collapsed panel, as two boxes: the ring with the labels above
    // and below it, and the band of labels left and right of it. The rest of the panel is empty there and
    // leaves the page underneath to the pointer.
    const radarShapes = [
        { left: 75.5, top: 7, width: 76, height: 104 },
        { left: 38, top: 21, width: 151, height: 77 },
    ];

    const radarBottom = 111;

    // How far the panel reaches up into the header's edge, in CSS pixels, so that its lowest label stays
    // clear of the title underneath.
    const lift = 14;

    // Placing the radar clear of the header's contents: the gap kept to them in CSS pixels, how much of
    // a line of text's height at its top and bottom is empty of ink, and how long a new place has to
    // stay the right one before the radar moves there (the header changes for a moment whenever the
    // pointer passes over another difficulty).
    const clearance = 2;
    const textInset = 0.17;
    const settleMilliseconds = 250;

    // Shown until the first answer has said which axes there are.
    const usualAxes = ['Narrow', 'Angles', 'Control', 'Sliders', 'Overlaps', 'Rhythm', 'Stamina', 'Spacing'];

    const textColour = 'rgb(242, 242, 242)';
    const secondaryTextColour = 'rgb(176, 176, 184)';
    const mutedTextColour = 'rgb(128, 128, 138)';

    const hostName = 'osu-map-analyzer';
    const svgNamespace = 'http://www.w3.org/2000/svg';

    const u = units => `${+(units * scale).toFixed(3)}px`;

    const styleSheet = `
        :host {
            position: absolute;
            right: 0;
            z-index: 100;
            display: block;
            width: ${u(panelWidth)};
            height: ${u(collapsedHeight)};
            pointer-events: none;
        }

        .panel {
            position: relative;
            width: 100%;
            height: 100%;
            font-family: Torus, Inter, "Helvetica Neue", Tahoma, Arial, "Segoe UI", sans-serif;
            font-size: ${u(8)};
            font-style: normal;
            font-weight: 400;
            line-height: 1.33;
            letter-spacing: normal;
            text-align: left;
            text-shadow: none;
            text-transform: none;
            white-space: nowrap;
            color: ${textColour};
            cursor: default;
            user-select: none;
        }

        .backing {
            position: absolute;
            left: 0;
            top: 0;
            box-sizing: border-box;
            width: 100%;
            background: rgba(20, 20, 28, 0.98);
            border: ${u(0.75)} solid rgba(255, 255, 255, 0.157);
            border-radius: ${u(8)};
        }

        .open .backing {
            pointer-events: auto;
        }

        .radar {
            position: absolute;
            left: 0;
            top: 0;
            display: block;
            overflow: visible;
        }

        .radar text {
            font-size: 7.5px;
            fill: ${textColour};
            dominant-baseline: central;
        }

        /* Over a bright cover the bare radar's labels need something dark behind them. */
        .radar .labels {
            filter: drop-shadow(0 0 0.6px rgba(0, 0, 0, 0.9)) drop-shadow(0 0.5px 1.5px rgba(0, 0, 0, 0.8));
        }

        .hit {
            position: absolute;
            pointer-events: auto;
        }

        .clip {
            position: absolute;
            left: 0;
            top: 0;
            width: 100%;
            overflow: hidden;
        }

        .header {
            position: absolute;
            left: ${u(contentLeft)};
            top: ${u(headerTop)};
            display: flex;
            align-items: flex-end;
            width: ${u(contentWidth)};
        }

        .summary {
            flex: 1 1 auto;
            min-width: 0;
            overflow: hidden;
            text-overflow: ellipsis;
            font-size: ${u(9)};
            font-weight: 600;
        }

        .status {
            flex: none;
            margin-left: ${u(6)};
            color: ${secondaryTextColour};
        }

        .details {
            position: absolute;
            left: ${u(contentLeft)};
            top: ${u(detailsTop)};
            width: ${u(contentWidth)};
        }

        .heading {
            display: flex;
            align-items: flex-end;
            height: ${u(headingHeight)};
        }

        .tag {
            margin-bottom: ${u(1)};
            padding: 0 ${u(5)} ${u(0.5)};
            border: ${u(0.75)} solid;
            border-radius: ${u(3)};
            font-weight: 600;
        }

        .row {
            display: grid;
            grid-template-columns: ${u(rowIndent)} ${u(labelWidth)} ${u(valueWidth)} ${u(trackGap + trackWidth)} ${u(percentileWidth)};
            align-items: center;
            height: ${u(rowHeight)};
            color: ${secondaryTextColour};
        }

        .row.stands-out {
            color: ${textColour};
        }

        .name {
            grid-column: 2;
        }

        .value {
            grid-column: 3;
            text-align: right;
        }

        .bar {
            position: relative;
            grid-column: 4;
            height: 100%;
        }

        .rank {
            grid-column: 5;
            text-align: right;
        }

        .row.stands-out .rank {
            font-weight: 600;
        }

        .track,
        .fill {
            position: absolute;
            left: ${u(trackGap)};
            top: 50%;
            height: ${u(3.5)};
            margin-top: ${u(-1.75)};
            border-radius: ${u(1.75)};
        }

        .track {
            width: ${u(trackWidth)};
            background: rgba(255, 255, 255, 0.18);
        }

        .fill {
            opacity: 0.7;
        }

        .row.stands-out .fill {
            opacity: 1;
        }

        .tick {
            position: absolute;
            top: 50%;
            width: ${u(0.75)};
            height: ${u(7)};
            margin-top: ${u(-3.5)};
            background: rgba(255, 255, 255, 0.667);
        }

        .caption {
            box-sizing: border-box;
            height: ${u(captionHeight)};
            padding-top: ${u(4)};
            font-size: ${u(7)};
            line-height: ${u(8.5)};
            white-space: pre;
            color: ${mutedTextColour};
        }
    `;

    // Analyses already asked for on this page, by beatmap and checksum.
    const known = new Map();

    let host = null;
    let parts = null;

    // What the panel is showing: the beatmap, what the page says about it, and the answer once it is here.
    let shown = null;

    let expandedHeight = headerTop + headerHeight + bottomPadding;
    let expansion = 0;
    let transition = null;
    let pointerInside = false;

    // Where the panel is within the header's box, where it is about to go, and whether the box has
    // changed since that was worked out.
    let placedTop = null;
    let wantedTop = null;
    let settleTimer = 0;
    let placementStale = true;

    // What the page itself says about the set's beatmaps (checksum, star rating), read once per page.
    let pageDataSource = null;
    let pageData = new Map();

    // After the page changed it is looked at again with the next frame, or after this long where no
    // frame comes (see scheduleUpdate).
    const updateWithinMilliseconds = 250;

    let updateScheduled = false;
    let stopped = false;

    function element(name, className, text) {
        const created = document.createElement(name);

        if (className)
            created.className = className;

        if (text != null)
            created.textContent = text;

        return created;
    }

    function shape(name, attributes) {
        const created = document.createElementNS(svgNamespace, name);

        for (const [key, value] of Object.entries(attributes))
            created.setAttribute(key, value);

        return created;
    }

    function create() {
        host = document.createElement(hostName);

        // The website swaps pages itself and keeps copies of them for going back; this is not part of one.
        host.setAttribute('data-turbo-temporary', '');
        host.setAttribute('data-turbolinks-temporary', '');

        const root = host.attachShadow({ mode: 'open' });
        const style = element('style', null, styleSheet);

        const panel = element('div', 'panel');
        const backing = element('div', 'backing');

        const radar = shape('svg', {
            class: 'radar',
            viewBox: `0 0 ${panelWidth} ${collapsedHeight}`,
            width: u(panelWidth),
            height: u(collapsedHeight),
        });

        const clip = element('div', 'clip');
        const header = element('div', 'header');
        const summary = element('span', 'summary');
        const status = element('span', 'status');
        const details = element('div', 'details');

        header.append(summary, status);
        clip.append(header, details);
        panel.append(backing, radar, clip);

        for (const area of radarShapes) {
            const hit = element('div', 'hit');

            hit.style.left = u(area.left);
            hit.style.top = u(area.top);
            hit.style.width = u(area.width);
            hit.style.height = u(area.height);
            panel.append(hit);
        }

        root.append(style, panel);

        parts = { panel, backing, radar, clip, summary, status, details, axes: null, level: null, typical: null };

        drawRadar(usualAxes);

        panel.addEventListener('mouseenter', () => {
            pointerInside = true;
            setExpanded(true);

            // What went wrong may have passed (the website not answering, say).
            if (shown && shown.answer && shown.answer.temporary)
                ask(shown);
        });

        panel.addEventListener('mouseleave', () => {
            pointerInside = false;
            setExpanded(false);
        });

        applyExpansion();
    }

    // Axis 0 points straight up; the rest follow clockwise.
    function radarPoint(count, index, radius) {
        const angle = (-90 + 360 / count * index) * Math.PI / 180;
        return [radarCentreX + radius * Math.cos(angle), radarCentreY + radius * Math.sin(angle)];
    }

    function pointsOf(levels) {
        return levels
            .map((level, index) => radarPoint(levels.length, index, radarRadius * (radarMinimum + (1 - radarMinimum) * Math.min(1, Math.max(0, level)))))
            .map(point => point.map(coordinate => coordinate.toFixed(2)).join(','))
            .join(' ');
    }

    function drawRadar(names) {
        const radar = parts.radar;
        const count = names.length;

        radar.replaceChildren();

        // The outer ring is the top of the scale: more of it than any reference map has.
        radar.append(shape('polygon', {
            points: pointsOf(names.map(() => 1)),
            fill: 'rgba(0, 0, 0, 0.314)',
            stroke: 'rgba(255, 255, 255, 0.784)',
            'stroke-width': 1,
            'stroke-linejoin': 'round',
        }));

        for (let i = 0; i < count; i++) {
            const [x, y] = radarPoint(count, i, radarRadius);

            radar.append(shape('line', {
                x1: radarCentreX,
                y1: radarCentreY,
                x2: x.toFixed(2),
                y2: y.toFixed(2),
                stroke: 'rgba(255, 255, 255, 0.353)',
                'stroke-width': 0.6,
            }));
        }

        parts.level = shape('polygon', {
            fill: 'rgba(255, 255, 255, 0.275)',
            stroke: textColour,
            'stroke-width': 1.3,
            'stroke-linejoin': 'round',
        });

        // Where maps of similar star rating usually are; the shape is read against it.
        parts.typical = shape('polygon', {
            fill: 'none',
            stroke: 'rgba(255, 255, 255, 0.667)',
            'stroke-width': 0.7,
            'stroke-dasharray': '2.1 1.4',
            'stroke-linejoin': 'round',
        });

        const labels = shape('g', { class: 'labels' });

        for (let i = 0; i < count; i++) {
            const angle = (-90 + 360 / count * i) * Math.PI / 180;
            const horizontal = Math.cos(angle);
            const vertical = Math.sin(angle);
            const [x, y] = radarPoint(count, i, radarRadius + 4);

            // Labels grow away from the radar: right of it on the right side, left on the left, centred
            // at top and bottom; above it at the top, below it at the bottom.
            const label = shape('text', {
                x: x.toFixed(2),
                y: (y + 5 * vertical - 1).toFixed(2),
                'text-anchor': horizontal > 0.1 ? 'start' : horizontal < -0.1 ? 'end' : 'middle',
            });

            label.textContent = names[i];
            labels.append(label);
        }

        radar.append(parts.level, parts.typical, labels);
        parts.axes = names.join('|');
    }

    function show(answer, statusText) {
        const { summary, status, details } = parts;

        details.replaceChildren();

        if (!answer || !answer.ok) {
            // Nothing to show: say why where the result would be.
            summary.textContent = (answer && answer.problem) || statusText || '';
            status.textContent = '';
            parts.level.setAttribute('points', '');
            parts.typical.setAttribute('points', '');
            setExpandedHeight(headerTop + headerHeight + bottomPadding);
            return;
        }

        const names = answer.axes.map(axis => axis.name);

        if (names.join('|') !== parts.axes)
            drawRadar(names);

        // Every axis is a level among all reference maps, so harder maps draw bigger shapes. The dashed
        // outline is what maps of this star rating usually draw.
        parts.level.setAttribute('points', pointsOf(answer.axes.map(axis => axis.level)));
        parts.typical.setAttribute('points', pointsOf(answer.axes.map(axis => axis.typical)));

        summary.textContent = `${answer.stars}★`;
        status.textContent = 'vs. maps of similar ★';

        let rows = 0;

        for (const group of answer.groups) {
            const colour = /^#[0-9a-f]{6}$/i.test(group.colour) ? group.colour : '#808080';
            const heading = element('div', 'heading');
            const tag = element('span', 'tag', group.name);

            tag.style.borderColor = colour;
            tag.style.background = colour + '5a';
            heading.append(tag);
            details.append(heading);

            for (const indicator of group.indicators) {
                const row = element('div', indicator.standsOut ? 'row stands-out' : 'row');
                const bar = element('span', 'bar');
                const fill = element('i', 'fill');
                const tick = element('i', 'tick');

                fill.style.background = colour;
                fill.style.width = u(trackWidth * indicator.level);
                tick.style.left = u(trackGap + trackWidth * indicator.typical - 0.375);

                bar.append(element('i', 'track'), fill, tick);
                row.append(element('span', 'name', indicator.name), element('span', 'value', indicator.value), bar, element('span', 'rank', String(indicator.percentile)));
                details.append(row);
                rows++;
            }
        }

        details.append(element('div', 'caption', 'bar: level among all maps · tick: typical for this ★\nnumber: rank among maps of similar ★ · D: circle diameter'));

        setExpandedHeight(detailsTop + answer.groups.length * headingHeight + rows * rowHeight + captionHeight + bottomPadding);
    }

    function setExpandedHeight(height) {
        expandedHeight = height;
        applyExpansion();
    }

    function setExpanded(expanded) {
        const target = expanded ? 1 : 0;

        parts.panel.classList.toggle('open', expanded);

        // From wherever the panel is now, taking as much of the full time as there is way left to go.
        const from = expansion;
        const duration = transitionMilliseconds * Math.abs(target - from);
        const started = performance.now();
        const mine = transition = {};

        const step = now => {
            if (transition !== mine)
                return;

            // A frame's time can lie a little before the moment the pointer arrived.
            const time = duration > 0 ? Math.min(1, Math.max(0, (now - started) / duration)) : 1;

            expansion = from + (target - from) * ease(time, target > from);
            applyExpansion();

            if (time < 1)
                requestAnimationFrame(step);
            else
                transition = null;
        };

        requestAnimationFrame(step);
    }

    // Opening starts at once and slows into place; closing starts and ends gently.
    function ease(time, opening) {
        if (opening)
            return 1 - Math.pow(1 - time, 3);

        return time < 0.5 ? 4 * time * time * time : 1 - Math.pow(-2 * time + 2, 3) / 2;
    }

    function applyExpansion() {
        const height = collapsedHeight + (expandedHeight - collapsedHeight) * expansion;
        const backing = Math.min(1, expansion / backingFadeShare);

        // The backing panel grows downwards from the radar's box; what is on it shows as far as it reaches.
        parts.backing.style.height = u(height);
        parts.backing.style.opacity = backing;
        parts.clip.style.height = u(Math.max(0, height - 1));
        parts.clip.style.opacity = expansion;
        parts.radar.style.opacity = collapsedRadarOpacity + (1 - collapsedRadarOpacity) * backing;
    }

    /** The beatmap the page is showing and the box of the header the panel goes in, or null. */
    function findTarget() {
        if (!/^\/beatmapsets\/\d+\/?$/.test(location.pathname))
            return null;

        const box = document.querySelector('.beatmapset-header__box--main');

        if (!box)
            return null;

        // The selected difficulty's link ends in "#<ruleset>/<beatmap id>", and so does the page's address.
        const selected = document.querySelector('.beatmapset-beatmap-picker__beatmap--active');
        const match = /^#([a-z]+)\/(\d+)$/.exec((selected && selected.hash) || location.hash);

        // Other rulesets, and osu! maps converted to them, are not what the indicators measure.
        if (!match || match[1] !== 'osu')
            return null;

        const beatmap = Number(match[2]);
        const data = pageDataOf(beatmap);

        // The star rating is the page's own: it is shown, and it picks the maps to compare with.
        if (!data)
            return null;

        return { box, beatmap, checksum: data.checksum, stars: data.stars };
    }

    function pageDataOf(beatmap) {
        const source = document.getElementById('json-beatmapset');

        if (source !== pageDataSource) {
            pageDataSource = source;
            pageData = new Map();

            try {
                for (const entry of JSON.parse(source.textContent).beatmaps || []) {
                    if (entry.mode === 'osu' && typeof entry.difficulty_rating === 'number')
                        pageData.set(entry.id, { stars: entry.difficulty_rating, checksum: typeof entry.checksum === 'string' ? entry.checksum : null });
                }
            } catch (error) {
                // A page without the data: no panel.
            }
        }

        return pageData.get(beatmap) || null;
    }

    function update() {
        if (stopped)
            return;

        const target = findTarget();

        if (!target) {
            if (host)
                host.remove();

            shown = null;
            return;
        }

        if (!host)
            create();

        if (host.parentElement !== target.box) {
            placedTop = null;
            wantedTop = null;
            placementStale = true;

            // A copy of a page the website kept may still carry an empty one.
            for (const stale of document.querySelectorAll(hostName)) {
                if (stale !== host)
                    stale.remove();
            }

            target.box.append(host);

            // Wherever the pointer was, it is not known to be here.
            if (pointerInside) {
                pointerInside = false;
                transition = null;
                expansion = 0;
                parts.panel.classList.remove('open');
                applyExpansion();
            }
        }

        if (placementStale) {
            placementStale = false;
            place(target.box);
        }

        if (!shown || shown.beatmap !== target.beatmap || shown.checksum !== target.checksum || shown.stars !== target.stars)
            ask(target);
    }

    /**
     * Puts the panel at the right of the header's box: at its top, or as far down as it takes for the
     * radar to cover none of the box's contents (a set with many difficulties, a long difficulty name).
     * Those have to stay readable and within reach of the pointer.
     */
    function place(box) {
        const bounds = box.getBoundingClientRect();

        // In the wide layout the beatmap's numbers stand right of the box, and the panel reaches up to them.
        const beside = box.parentElement.querySelector('.beatmapset-header__box--stats');
        const besideBounds = beside ? beside.getBoundingClientRect() : null;
        const reach = besideBounds && besideBounds.left >= bounds.right && besideBounds.top < bounds.bottom ? Math.round(besideBounds.left - bounds.right) : 0;
        const right = `${-reach}px`;

        if (host.style.right !== right)
            host.style.right = right;

        const left = bounds.width + reach - panelWidth * scale;
        const contents = contentsOf(box, bounds);

        let top = -lift;
        let free = false;

        // Each round moves the radar below whatever it covers where it is; a dozen rounds is every row
        // the box has.
        for (let round = 0; round < 12 && !free; round++) {
            let needed = top;

            for (const area of radarShapes) {
                const areaLeft = left + area.left * scale;
                const areaRight = areaLeft + area.width * scale;
                const areaTop = top + area.top * scale;
                const areaBottom = areaTop + area.height * scale;

                for (const content of contents) {
                    if (content.right > areaLeft && content.left < areaRight && content.bottom > areaTop && content.top < areaBottom)
                        needed = Math.max(needed, content.bottom + clearance - area.top * scale);
                }
            }

            free = needed === top;
            top = needed;
        }

        // Nowhere in the box is free: then the usual place, over whatever is there.
        if (!free || top + radarBottom * scale > bounds.height)
            top = -lift;

        moveTo(Math.round(top));
    }

    function moveTo(top) {
        if (top === wantedTop)
            return;

        wantedTop = top;
        clearTimeout(settleTimer);

        const apply = () => {
            placedTop = wantedTop;
            host.style.top = `${placedTop}px`;
        };

        if (placedTop === null)
            apply();
        else
            settleTimer = setTimeout(apply, settleMilliseconds);
    }

    /** What is in the header's box, as boxes measured from its corner: its texts, pictures, links and buttons. */
    function contentsOf(box, bounds) {
        const found = [];

        const add = (rectangle, inset) => {
            if (rectangle.width > 0 && rectangle.height > 0) {
                found.push({
                    left: rectangle.left - bounds.left,
                    right: rectangle.right - bounds.left,
                    top: rectangle.top - bounds.top + rectangle.height * inset,
                    bottom: rectangle.bottom - bounds.top - rectangle.height * inset,
                });
            }
        };

        const walker = document.createTreeWalker(box, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT);
        const range = document.createRange();

        for (let node = walker.nextNode(); node; node = walker.nextNode()) {
            if (node.nodeType === Node.TEXT_NODE) {
                if (node.nodeValue.trim() === '')
                    continue;

                range.selectNodeContents(node);

                for (const line of range.getClientRects())
                    add(line, textInset);
            } else if (node !== host && node.matches('a, button, img') && getComputedStyle(node).display !== 'inline') {
                // Icons and buttons; a link within a line of text is covered by its text.
                add(node.getBoundingClientRect(), 0);
            }
        }

        return found;
    }

    async function ask({ beatmap, checksum, stars }) {
        const key = `${beatmap}:${checksum}:${stars}`;
        const asking = shown = { beatmap, checksum, stars, answer: null };

        let answer = known.get(key);

        if (!answer) {
            show(null, 'Analysing…');

            try {
                answer = await chrome.runtime.sendMessage({ type: 'analyze', beatmap, checksum, stars });
            } catch (error) {
                // The extension was reloaded or removed while the page stayed open: this copy of the
                // script can no longer reach it, and a new one takes over when the page is loaded again.
                stop();
                return;
            }

            if (!answer || typeof answer !== 'object')
                answer = { ok: false, temporary: true, problem: 'No answer from the extension' };

            // What will be the same the next time is kept; what may have passed by then is asked again.
            if (!answer.temporary)
                known.set(key, answer);
        }

        // Another beatmap was selected meanwhile.
        if (shown !== asking)
            return;

        asking.answer = answer;
        show(answer);
    }

    function stop() {
        stopped = true;
        observer.disconnect();
        clearTimeout(settleTimer);

        if (host)
            host.remove();
    }

    function scheduleUpdate() {
        if (updateScheduled || stopped)
            return;

        updateScheduled = true;

        // With the next frame, so that a burst of changes is looked at once. A page that is not being
        // drawn (a tab opened in the background) gets no frames, so a timer stands in for the frame:
        // the panel is then ready by the time the tab is looked at.
        let frame = 0;
        let timer = 0;

        const run = () => {
            cancelAnimationFrame(frame);
            clearTimeout(timer);
            updateScheduled = false;
            update();
        };

        frame = requestAnimationFrame(run);
        timer = setTimeout(run, updateWithinMilliseconds);
    }

    for (const stale of document.querySelectorAll(hostName))
        stale.remove();

    // The website changes pages and difficulties without loading anew, so the page is watched instead:
    // every change is a cue to look again at what is shown, at most once per frame.
    const observer = new MutationObserver(records => {
        const box = host && host.parentElement;

        if (box && !placementStale)
            placementStale = records.some(record => box.contains(record.target));

        scheduleUpdate();
    });

    observer.observe(document.documentElement, {
        subtree: true,
        childList: true,
        characterData: true,
        attributes: true,
        attributeFilter: ['class', 'href'],
    });

    const layoutChanged = () => {
        placementStale = true;
        scheduleUpdate();
    };

    addEventListener('hashchange', scheduleUpdate);
    addEventListener('popstate', scheduleUpdate);
    addEventListener('resize', layoutChanged);

    // The website's font arrives after its texts, and changes how far they reach.
    document.fonts.addEventListener('loadingdone', layoutChanged);

    document.addEventListener('visibilitychange', () => {
        // Coming back to the page is as good a moment as any to try again what did not work.
        if (!document.hidden && !stopped && shown && shown.answer && shown.answer.temporary)
            ask(shown);
    });

    update();
})();
