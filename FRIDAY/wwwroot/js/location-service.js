(function (global) {
    "use strict";

    /**
     * Browser-native Geolocation Service for FRIDAY.
     * Strictly permission-based and local-only: never persists coordinates to SQLite
     * or sends raw coordinates to Groq, MCP, or external APIs.
     */
    const LocationStates = Object.freeze({
        LOCATION_DISABLED: "LOCATION_DISABLED",
        LOCATION_REQUESTING: "LOCATION_REQUESTING",
        LOCATION_ACTIVE: "LOCATION_ACTIVE",
        LOCATION_TRACKING: "LOCATION_TRACKING",
        LOCATION_DENIED: "LOCATION_DENIED",
        LOCATION_UNAVAILABLE: "LOCATION_UNAVAILABLE",
        LOCATION_ERROR: "LOCATION_ERROR",
        DISABLED: "LOCATION_DISABLED",
        REQUESTING: "LOCATION_REQUESTING",
        ACTIVE: "LOCATION_ACTIVE",
        TRACKING: "LOCATION_TRACKING",
        DENIED: "LOCATION_DENIED",
        UNAVAILABLE: "LOCATION_UNAVAILABLE",
        ERROR: "LOCATION_ERROR"
    });

    const StateLabels = Object.freeze({
        LOCATION_DISABLED: "Inactive",
        LOCATION_REQUESTING: "Waiting for permission",
        LOCATION_ACTIVE: "Active",
        LOCATION_TRACKING: "Tracking",
        LOCATION_DENIED: "Permission denied",
        LOCATION_UNAVAILABLE: "Unavailable",
        LOCATION_ERROR: "Error"
    });

    function mapGeolocationError(err) {
        const code = typeof err?.code === "number" ? err.code : 0;
        switch (code) {
            case 1:
                return {
                    state: LocationStates.DENIED,
                    code: "permission-denied",
                    message: "Location access is disabled. Please allow location permission in your browser and try again."
                };
            case 2:
                return {
                    state: LocationStates.UNAVAILABLE,
                    code: "position-unavailable",
                    message: "I couldn't determine your current location. Please check that your device's location services are enabled."
                };
            case 3:
                return {
                    state: LocationStates.ERROR,
                    code: "timeout",
                    message: "The location request took too long. Please try again."
                };
            default:
                return {
                    state: LocationStates.ERROR,
                    code: "error",
                    message: "I couldn't retrieve your location right now. Please try again."
                };
        }
    }

    function buildInsecureContextMessage(globalObj) {
        const loc = globalObj?.location;
        const originLabel = loc?.origin && loc.origin !== "null"
            ? loc.origin
            : `${loc?.protocol || "http:"}//${loc?.hostname || "this-device"}${loc?.port ? ":" + loc.port : ""}`;
        const httpsPortHint = loc?.hostname ? `https://${loc.hostname}:7235` : "https://localhost:7235";
        return `Location permission requires a secure HTTPS browser context. Opening FRIDAY over plain HTTP (${originLabel}) prevents browser geolocation access on phones and remote devices. Use HTTPS (${httpsPortHint}) or localhost instead.`;
    }

    function toCoordsSnapshot(position) {
        const c = position?.coords || {};
        return {
            latitude: typeof c.latitude === "number" ? c.latitude : null,
            longitude: typeof c.longitude === "number" ? c.longitude : null,
            accuracy: typeof c.accuracy === "number" && Number.isFinite(c.accuracy) && c.accuracy >= 0 ? c.accuracy : null
        };
    }

    class LocationService {
        constructor() {
            this._state = LocationStates.DISABLED;
            this._watchId = null;
            this._coords = null;
            this._timestampMs = null;
            this._error = null;
            this._listeners = new Set();
        }

        isSupported() {
            return Boolean(
                global.navigator
                && global.navigator.geolocation
                && typeof global.navigator.geolocation.getCurrentPosition === "function"
                && typeof global.navigator.geolocation.watchPosition === "function"
            );
        }

        isSecureOrigin() {
            if (typeof global.isSecureContext === "boolean") {
                return global.isSecureContext;
            }
            const proto = global.location?.protocol || "";
            const host = (global.location?.hostname || "").toLowerCase();
            return proto === "https:" || host === "localhost" || host === "127.0.0.1";
        }

        isTracking() {
            return this._watchId !== null;
        }

        getState() {
            return this._state;
        }

        getSnapshot() {
            return {
                state: this._state,
                statusLabel: StateLabels[this._state] || "Inactive",
                isTracking: this._watchId !== null || this._state === LocationStates.TRACKING,
                coords: this._coords ? { ...this._coords } : null,
                timestampMs: this._timestampMs,
                error: this._error ? { ...this._error } : null
            };
        }

        subscribe(listener) {
            if (typeof listener !== "function") return () => {};
            this._listeners.add(listener);
            return () => this._listeners.delete(listener);
        }

        _emit() {
            const snap = this.getSnapshot();
            this._listeners.forEach(fn => {
                try {
                    fn(snap);
                } catch {
                    // Never allow a UI subscriber error to break geolocation state handling
                }
            });
            return snap;
        }

        _validatePreconditions() {
            if (!this.isSupported()) {
                this._state = LocationStates.ERROR;
                this._error = {
                    code: "unsupported",
                    message: "Geolocation is not supported by this browser."
                };
                return this._emit();
            }

            if (!this.isSecureOrigin()) {
                this._state = LocationStates.ERROR;
                this._error = {
                    code: "insecure-context",
                    message: buildInsecureContextMessage(global)
                };
                return this._emit();
            }

            return null;
        }

        getInsecureContextWarning() {
            return this.isSecureOrigin() ? null : buildInsecureContextMessage(global);
        }

        formatForAssistant(snapshot = null) {
            const snap = snapshot || this.getSnapshot();
            if (!snap?.coords || snap.coords.latitude === null || snap.coords.longitude === null) {
                const errText = snap?.error?.message || "I couldn't retrieve your location right now. Please try again.";
                return { chatMessage: errText, voiceMessage: errText };
            }

            const latApprox = snap.coords.latitude.toFixed(4);
            const lngApprox = snap.coords.longitude.toFixed(4);
            const hasAcc = typeof snap.coords.accuracy === "number" && Number.isFinite(snap.coords.accuracy);
            const accRound = hasAcc ? Math.round(snap.coords.accuracy) : null;

            const chatAcc = accRound !== null ? ` (accuracy ±${accRound} meters)` : "";
            const voiceAcc = accRound !== null ? `, with accuracy within about ${accRound} meters` : "";

            return {
                chatMessage: `You're currently at approximately **${latApprox}, ${lngApprox}**${chatAcc}. I've marked your current position on the map. *(Coordinates stay local in your browser and are not saved to SQLite or sent to Groq.)*`,
                voiceMessage: `You're currently at approximately ${latApprox} latitude and ${lngApprox} longitude${voiceAcc}. I've marked your location on the map.`
            };
        }

        getCurrentLocation() {
            const blockedSnap = this._validatePreconditions();
            if (blockedSnap) {
                return Promise.resolve(blockedSnap);
            }

            const wasTracking = this._watchId !== null;
            this._error = null;
            if (!wasTracking) {
                this._state = LocationStates.REQUESTING;
                this._emit();
            }

            return new Promise(resolve => {
                try {
                    global.navigator.geolocation.getCurrentPosition(
                        (position) => {
                            this._coords = toCoordsSnapshot(position);
                            this._timestampMs = typeof position.timestamp === "number" ? position.timestamp : Date.now();
                            this._error = null;
                            this._state = this._watchId !== null ? LocationStates.TRACKING : LocationStates.ACTIVE;
                            resolve(this._emit());
                        },
                        (geoErr) => {
                            const mapped = mapGeolocationError(geoErr);
                            if (mapped.state === LocationStates.DENIED && this._watchId !== null) {
                                this._clearBrowserWatch();
                            }
                            this._state = mapped.state;
                            this._error = { code: mapped.code, message: mapped.message };
                            resolve(this._emit());
                        },
                        {
                            enableHighAccuracy: true,
                            timeout: 15000,
                            maximumAge: 0
                        }
                    );
                } catch {
                    this._state = LocationStates.ERROR;
                    this._error = {
                        code: "error",
                        message: "I couldn't retrieve your location right now. Please try again."
                    };
                    resolve(this._emit());
                }
            });
        }

        startTracking() {
            const blockedSnap = this._validatePreconditions();
            if (blockedSnap) {
                return Promise.resolve(blockedSnap);
            }

            // Guarantee only one active watchPosition subscription exists
            this._clearBrowserWatch();
            this._error = null;
            this._state = LocationStates.REQUESTING;
            this._emit();

            return new Promise(resolve => {
                let firstEventSettled = false;
                let syncDenied = false;

                try {
                    const watchId = global.navigator.geolocation.watchPosition(
                        (position) => {
                            this._coords = toCoordsSnapshot(position);
                            this._timestampMs = typeof position.timestamp === "number" ? position.timestamp : Date.now();
                            this._error = null;
                            this._state = LocationStates.TRACKING;
                            const snap = this._emit();
                            if (!firstEventSettled) {
                                firstEventSettled = true;
                                resolve(snap);
                            }
                        },
                        (geoErr) => {
                            const mapped = mapGeolocationError(geoErr);
                            // Immediately stop watcher on denial so permission is never spammed
                            if (mapped.state === LocationStates.DENIED) {
                                syncDenied = true;
                                this._clearBrowserWatch();
                            }
                            this._state = mapped.state;
                            this._error = { code: mapped.code, message: mapped.message };
                            const snap = this._emit();
                            if (!firstEventSettled) {
                                firstEventSettled = true;
                                resolve(snap);
                            }
                        },
                        {
                            enableHighAccuracy: true,
                            timeout: 15000,
                            maximumAge: 5000
                        }
                    );

                    if (syncDenied) {
                        try {
                            global.navigator.geolocation.clearWatch(watchId);
                        } catch {
                            // Ignore browser cleanup failure
                        }
                        this._watchId = null;
                    } else {
                        this._watchId = watchId;
                    }
                } catch {
                    this._clearBrowserWatch();
                    this._state = LocationStates.ERROR;
                    this._error = {
                        code: "error",
                        message: "Unable to start live location tracking right now."
                    };
                    const snap = this._emit();
                    if (!firstEventSettled) {
                        firstEventSettled = true;
                        resolve(snap);
                    }
                }
            });
        }

        stopTracking() {
            const hadWatch = this._watchId !== null;
            this._clearBrowserWatch();
            this._error = null;
            this._state = LocationStates.DISABLED;
            return {
                stopped: hadWatch,
                snapshot: this._emit()
            };
        }

        _clearBrowserWatch() {
            if (this._watchId !== null && this.isSupported()) {
                try {
                    global.navigator.geolocation.clearWatch(this._watchId);
                } catch {
                    // Ignore browser cleanup failure
                }
            }
            this._watchId = null;
        }

        dispose() {
            this._clearBrowserWatch();
            this._state = LocationStates.DISABLED;
            this._listeners.clear();
        }
    }

    let sharedInstance = null;

    global.FridayLocationStates = LocationStates;
    global.LocationService = LocationService;
    global.FridayLocationService = {
        LocationService,
        States: LocationStates,
        getShared: function () {
            if (!sharedInstance) {
                sharedInstance = new LocationService();
            }
            return sharedInstance;
        }
    };
})(window);
