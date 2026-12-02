(function (global) {
    "use strict";

    /**
     * Connects LocationService + LeafletMap to FRIDAY Location HUD views
     * and provides flexible natural-language intent detection for Chat and Voice commands.
     */
    function formatTimestamp(ms) {
        if (!ms || !Number.isFinite(ms)) return "Not updated yet";
        return new Date(ms).toLocaleTimeString([], { hour: "numeric", minute: "2-digit", second: "2-digit" });
    }

    function formatAccuracy(accuracy) {
        if (typeof accuracy !== "number" || !Number.isFinite(accuracy) || accuracy < 0) {
            return "Unavailable";
        }
        return `± ${Math.round(accuracy)} meters`;
    }

    function normalizeCommand(rawText) {
        let s = String(rawText || "").trim().toLowerCase();
        s = s
            .replace(/\bwhat'?s\b/g, "what is")
            .replace(/\bwhere'?s\b/g, "where is")
            .replace(/\bi'?m\b/g, "i am")
            .replace(/[?!.,'"]+/g, " ")
            .replace(/\s+/g, " ")
            .trim();

        // Strip common assistant wake words and polite conversational openers iteratively
        s = s
            .replace(/^(?:hey|ok|okay|hi|hello)\s+friday\b\s*/i, "")
            .replace(/^friday\b\s*/i, "")
            .replace(/^(?:can you|could you|would you|will you|please)\s+/i, "")
            .replace(/^please\s+/i, "")
            .trim();

        return s;
    }

    const EXCLUDED_DOMAIN_TERMS = /\b(task|tasks|todo|schedule|event|events|meeting|meetings|appointment|appointments|note|notes|project|projects|expense|expenses|budget|budgets|spending|finance|health|wellness|sleep|weight|workout|file|files|document|documents|report|reports|name|profile|demo|delete|remove)\b/i;

    const STOP_TRACKING_PATTERNS = [
        /^stop tracking(?: my| live)?(?: current)?(?: location| position| gps)?(?:\s+(?:me|now|please))?$/,
        /^stop tracking me(?:\s+(?:now|please))?$/,
        /^(?:stop|disable|turn off|end|cancel|pause)\s+(?:my\s+)?(?:live\s+)?location tracking(?:\s+(?:now|please))?$/
    ];

    const START_TRACKING_PATTERNS = [
        /^(?:start|begin|resume|continue)\s+tracking(?: my| live)?(?: current)?(?: location| position)?(?:\s+(?:now|please))?$/,
        /^keep tracking(?: my| live)?(?: current)? location(?:\s+(?:now|please))?$/,
        /^track\s+(?:me|my location|my current location)(?:\s+(?:live|continuously|now|please))?$/,
        /^(?:enable|turn on|activate)\s+(?:my\s+)?(?:live\s+)?location tracking(?:\s+(?:now|please))?$/
    ];

    const CENTER_MAP_PATTERNS = [
        /^center(?:\s+the)?(?:\s+map)?\s+on\s+(?:my\s+)?(?:current\s+)?(?:location|position)(?:\s+(?:now|please))?$/,
        /^recenter(?:\s+the)?(?:\s+map)?(?:\s+on\s+(?:my\s+)?location)?$/
    ];

    const LOCATE_PATTERNS = [
        /^where am i(?:\s+right now|\s+currently|\s+now)?$/,
        /^where is my (?:phone|device|location|current location)(?:\s+right now|\s+now)?$/,
        /^locate me(?:\s+(?:right now|now|please|on the map))?$/,
        /^(?:find|get|check|show|display|open|tell me)\s+(?:me\s+)?(?:my\s+)?(?:current\s+|live\s+)?(?:location|position)(?:\s+on(?: the)? map)?(?:\s+right now|\s+now)?$/,
        /^show(?: me)? where i am(?:\s+right now)?(?:\s+on(?: the)? map)?$/,
        /^what is my(?:\s+current)?(?:\s+gps)?\s+(?:location|position|coordinates)(?:\s+right now|\s+now)?$/,
        /^what are my(?:\s+current)?(?:\s+gps)?\s+coordinates(?:\s+right now|\s+now)?$/,
        /^(?:give|tell|show)(?:\s+me)?\s+my(?:\s+current)?(?:\s+gps)?\s+coordinates(?:\s+right now|\s+now)?$/,
        /^(?:open|show)(?:\s+the)?\s+(?:location\s+)?map$/
    ];

    const FridayLocationIntent = {
        parse: function (rawText) {
            const norm = normalizeCommand(rawText);
            if (!norm || EXCLUDED_DOMAIN_TERMS.test(norm)) {
                return null;
            }

            if (STOP_TRACKING_PATTERNS.some(rx => rx.test(norm))) {
                return { action: "stop_tracking", rawText };
            }
            if (START_TRACKING_PATTERNS.some(rx => rx.test(norm))) {
                return { action: "start_tracking", rawText };
            }
            if (CENTER_MAP_PATTERNS.some(rx => rx.test(norm))) {
                return { action: "center", rawText };
            }
            if (LOCATE_PATTERNS.some(rx => rx.test(norm))) {
                return { action: "locate", rawText };
            }
            return null;
        }
    };

    function createLocationPanelController(config = {}) {
        const States = global.FridayLocationStates;
        const service = config.service || global.FridayLocationService?.getShared();
        if (!service || !States) return null;

        const mapContainerEl = typeof config.mapContainer === "string"
            ? document.getElementById(config.mapContainer)
            : config.mapContainer;

        if (!mapContainerEl) return null;

        const mapOptions = {
            tileUrl: config.tileUrl || mapContainerEl.getAttribute("data-tile-url") || "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
            attribution: config.attribution || mapContainerEl.getAttribute("data-attribution") || "© OpenStreetMap contributors",
            defaultZoom: Number(config.defaultZoom || mapContainerEl.getAttribute("data-default-zoom") || 16),
            maxZoom: Number(config.maxZoom || mapContainerEl.getAttribute("data-max-zoom") || 19)
        };

        const map = new global.LeafletMap(mapContainerEl, mapOptions);

        const els = {
            statusBadge: config.statusBadgeEl || null,
            stateCode: config.stateCodeEl || null,
            trackingBadge: config.trackingBadgeEl || null,
            accuracy: config.accuracyEl || null,
            latitude: config.latitudeEl || null,
            longitude: config.longitudeEl || null,
            lastUpdate: config.lastUpdateEl || null,
            errorBanner: config.errorBannerEl || null,
            errorText: config.errorTextEl || null,
            secureBanner: config.secureBannerEl || null,
            secureText: config.secureTextEl || null,
            locateBtn: config.locateBtnEl || null,
            startTrackBtn: config.startTrackBtnEl || null,
            stopTrackBtn: config.stopTrackBtnEl || null,
            centerBtn: config.centerBtnEl || null
        };

        let forceCenterNextFix = false;

        if (config.initImmediately !== false) {
            map.init();
        }

        // Proactively inform plain HTTP LAN/phone sessions that browser geolocation requires HTTPS
        const insecureWarning = service.getInsecureContextWarning?.();
        if (insecureWarning && els.secureBanner && els.secureText) {
            els.secureText.textContent = insecureWarning;
            els.secureBanner.classList.remove("d-none");
        }

        function renderSnapshot(snap) {
            if (!snap) return;

            if (els.statusBadge) {
                els.statusBadge.textContent = `Location Status: ${snap.statusLabel}`;
                els.statusBadge.setAttribute("data-location-state", snap.state);
            }
            if (els.stateCode) {
                els.stateCode.textContent = snap.state;
            }
            if (els.trackingBadge) {
                els.trackingBadge.textContent = snap.isTracking ? "Tracking: ON" : "Tracking: OFF";
                els.trackingBadge.classList.toggle("is-tracking-on", snap.isTracking);
            }

            const hasCoords = Boolean(snap.coords && snap.coords.latitude !== null && snap.coords.longitude !== null);
            if (hasCoords) {
                if (els.latitude) els.latitude.textContent = snap.coords.latitude.toFixed(6);
                if (els.longitude) els.longitude.textContent = snap.coords.longitude.toFixed(6);
                if (els.accuracy) els.accuracy.textContent = formatAccuracy(snap.coords.accuracy);
                if (els.lastUpdate) els.lastUpdate.textContent = formatTimestamp(snap.timestampMs);

                if (map.isInitialized() || config.autoInitOnFix) {
                    map.updateLocation(
                        {
                            latitude: snap.coords.latitude,
                            longitude: snap.coords.longitude,
                            accuracy: snap.coords.accuracy,
                            timestampLabel: formatTimestamp(snap.timestampMs),
                            statusLabel: snap.statusLabel
                        },
                        { center: forceCenterNextFix }
                    );
                    forceCenterNextFix = false;
                }
            }

            if (els.errorBanner && els.errorText) {
                if (snap.error && snap.error.message) {
                    els.errorText.textContent = snap.error.message;
                    els.errorBanner.classList.remove("d-none");
                } else {
                    els.errorText.textContent = "";
                    els.errorBanner.classList.add("d-none");
                }
            }

            const isRequesting = snap.state === States.LOCATION_REQUESTING && !snap.isTracking;
            if (els.locateBtn) {
                els.locateBtn.disabled = isRequesting;
            }
            if (els.startTrackBtn) {
                els.startTrackBtn.disabled = snap.isTracking;
                els.startTrackBtn.classList.toggle("is-tracking", snap.isTracking);
            }
            if (els.stopTrackBtn) {
                els.stopTrackBtn.disabled = !snap.isTracking;
            }
            if (els.centerBtn) {
                els.centerBtn.disabled = !hasCoords;
            }
        }

        const unsubscribe = service.subscribe(renderSnapshot);

        async function locateMe() {
            map.init();
            forceCenterNextFix = true;
            const snap = await service.getCurrentLocation();
            map.invalidateSize();
            return snap;
        }

        async function startTracking() {
            map.init();
            forceCenterNextFix = true;
            const snap = await service.startTracking();
            map.invalidateSize();
            return snap;
        }

        function stopTracking() {
            const res = service.stopTracking();
            return res.snapshot;
        }

        function centerOnLocation() {
            map.init();
            if (!map.centerOnLocation()) {
                return locateMe();
            }
            return Promise.resolve(service.getSnapshot());
        }

        function formatForAssistant(snap = null) {
            return service.formatForAssistant(snap);
        }

        function ensureMapVisible() {
            map.init();
            global.requestAnimationFrame(() => map.invalidateSize());
        }

        function onLocateClick() { locateMe(); }
        function onStartClick() { startTracking(); }
        function onStopClick() { stopTracking(); }
        function onCenterClick() { centerOnLocation(); }

        els.locateBtn?.addEventListener("click", onLocateClick);
        els.startTrackBtn?.addEventListener("click", onStartClick);
        els.stopTrackBtn?.addEventListener("click", onStopClick);
        els.centerBtn?.addEventListener("click", onCenterClick);

        function cleanup() {
            unsubscribe();
            els.locateBtn?.removeEventListener("click", onLocateClick);
            els.startTrackBtn?.removeEventListener("click", onStartClick);
            els.stopTrackBtn?.removeEventListener("click", onStopClick);
            els.centerBtn?.removeEventListener("click", onCenterClick);
            service.stopTracking();
            map.destroy();
        }

        global.addEventListener("pagehide", cleanup, { once: true });

        // Render initial state without prompting browser geolocation on load
        renderSnapshot(service.getSnapshot());

        return {
            locateMe,
            startTracking,
            stopTracking,
            centerOnLocation,
            formatForAssistant,
            ensureMapVisible,
            invalidateSize: () => map.invalidateSize(),
            getSnapshot: () => service.getSnapshot(),
            destroy: cleanup
        };
    }

    global.FridayLocationIntent = FridayLocationIntent;
    global.initFridayLocationPanel = createLocationPanelController;
})(window);
