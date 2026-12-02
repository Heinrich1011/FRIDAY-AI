(function (global) {
    "use strict";

    /**
     * Reusable Leaflet + OpenStreetMap wrapper for FRIDAY.
     * Enforces single initialization per container lifecycle, custom HUD marker styling,
     * real browser accuracy radius circle, and responsive invalidateSize cleanup.
     */
    const DEFAULT_TILE_URL = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    const DEFAULT_ATTRIBUTION = "© OpenStreetMap contributors";

    function resolveContainer(containerOrId) {
        if (typeof containerOrId === "string") {
            return document.getElementById(containerOrId);
        }
        return containerOrId || null;
    }

    function escapeHtml(raw) {
        return String(raw ?? "")
            .replace(/&/g, "&amp;")
            .replace(/</g, "&lt;")
            .replace(/>/g, "&gt;")
            .replace(/"/g, "&quot;")
            .replace(/'/g, "&#39;");
    }

    class LeafletMap {
        constructor(containerOrId, options = {}) {
            this._containerOrId = containerOrId;
            this._options = {
                tileUrl: options.tileUrl || DEFAULT_TILE_URL,
                attribution: options.attribution || DEFAULT_ATTRIBUTION,
                defaultZoom: Number.isFinite(Number(options.defaultZoom)) ? Number(options.defaultZoom) : 16,
                maxZoom: Number.isFinite(Number(options.maxZoom)) ? Number(options.maxZoom) : 19
            };
            this._container = null;
            this._map = null;
            this._tileLayer = null;
            this._marker = null;
            this._accuracyCircle = null;
            this._hasCentered = false;
            this._resizeObserver = null;
            this._onWindowResize = null;
        }

        isAvailable() {
            return typeof global.L !== "undefined";
        }

        isInitialized() {
            return Boolean(this._map);
        }

        init() {
            if (this._map) {
                return this._map;
            }

            if (!this.isAvailable()) {
                return null;
            }

            const container = resolveContainer(this._containerOrId);
            if (!container) {
                return null;
            }

            // Guard against leftover Leaflet state if DOM node was previously initialized
            if (container._leaflet_id) {
                container._leaflet_id = undefined;
                container.innerHTML = "";
            }

            this._container = container;
            this._map = global.L.map(container, {
                center: [14.5995, 120.9842],
                zoom: 3,
                minZoom: 2,
                maxZoom: this._options.maxZoom,
                zoomControl: true
            });

            this._tileLayer = global.L.tileLayer(this._options.tileUrl, {
                attribution: this._options.attribution,
                maxZoom: this._options.maxZoom
            });
            this._tileLayer.addTo(this._map);

            this._bindResizeHandling(container);
            return this._map;
        }

        _bindResizeHandling(container) {
            this._onWindowResize = () => this.invalidateSize();
            global.addEventListener("resize", this._onWindowResize);

            if (typeof global.ResizeObserver === "function") {
                this._resizeObserver = new global.ResizeObserver(() => {
                    this.invalidateSize();
                });
                this._resizeObserver.observe(container);
            }
        }

        invalidateSize() {
            if (!this._map || !this._container) return;
            if (this._container.offsetWidth === 0 || this._container.offsetHeight === 0) return;
            try {
                this._map.invalidateSize({ animate: false });
            } catch {
                // Ignore resize race during teardown
            }
        }

        _createMarkerIcon() {
            return global.L.divIcon({
                className: "friday-map-marker-host",
                html: '<div class="friday-map-marker" aria-label="Your current location"><span class="friday-map-marker-pulse"></span><span class="friday-map-marker-core"></span></div>',
                iconSize: [28, 28],
                iconAnchor: [14, 14],
                popupAnchor: [0, -14]
            });
        }

        updateLocation(locationData = {}, options = {}) {
            const lat = Number(locationData.latitude);
            const lng = Number(locationData.longitude);
            if (!Number.isFinite(lat) || !Number.isFinite(lng)) return false;

            const map = this.init();
            if (!map) return false;

            const latLng = [lat, lng];
            const accuracy = typeof locationData.accuracy === "number" && Number.isFinite(locationData.accuracy) && locationData.accuracy >= 0
                ? locationData.accuracy
                : null;
            const timestampLabel = locationData.timestampLabel || "Just now";
            const statusLabel = locationData.statusLabel || "Active";

            const popupHtml = `
                <div class="friday-map-popup">
                    <div class="fw-bold text-info mb-1">FRIDAY Current Location</div>
                    <div><strong>Status:</strong> ${escapeHtml(statusLabel)}</div>
                    <div><strong>Coordinates:</strong> ${lat.toFixed(6)}, ${lng.toFixed(6)}</div>
                    <div><strong>Accuracy:</strong> ${accuracy !== null ? `&plusmn;${Math.round(accuracy)} meters` : "Unavailable"}</div>
                    <div><strong>Updated:</strong> ${escapeHtml(timestampLabel)}</div>
                </div>`;

            if (!this._marker) {
                this._marker = global.L.marker(latLng, {
                    icon: this._createMarkerIcon(),
                    title: "FRIDAY Current Location"
                }).addTo(map);
                this._marker.bindPopup(popupHtml);
            } else {
                this._marker.setLatLng(latLng);
                this._marker.setPopupContent(popupHtml);
            }

            if (accuracy !== null) {
                if (!this._accuracyCircle) {
                    this._accuracyCircle = global.L.circle(latLng, {
                        radius: accuracy,
                        color: "#38bdf8",
                        weight: 1.5,
                        opacity: 0.75,
                        fillColor: "#06b6d4",
                        fillOpacity: 0.14
                    }).addTo(map);
                } else {
                    this._accuracyCircle.setLatLng(latLng);
                    this._accuracyCircle.setRadius(accuracy);
                }
            } else if (this._accuracyCircle) {
                map.removeLayer(this._accuracyCircle);
                this._accuracyCircle = null;
            }

            const shouldRecenter = options.center === true || !this._hasCentered;
            if (shouldRecenter) {
                const targetZoom = Math.max(map.getZoom() || 0, this._options.defaultZoom);
                map.setView(latLng, targetZoom, { animate: this._hasCentered });
                this._hasCentered = true;
            } else {
                map.panTo(latLng, { animate: true });
            }

            global.requestAnimationFrame(() => this.invalidateSize());
            return true;
        }

        centerOnLocation() {
            if (!this._map || !this._marker) return false;
            const latLng = this._marker.getLatLng();
            const targetZoom = Math.max(this._map.getZoom() || 0, this._options.defaultZoom);
            this._map.setView(latLng, targetZoom, { animate: true });
            this._hasCentered = true;
            this.invalidateSize();
            return true;
        }

        destroy() {
            if (this._resizeObserver) {
                this._resizeObserver.disconnect();
                this._resizeObserver = null;
            }
            if (this._onWindowResize) {
                global.removeEventListener("resize", this._onWindowResize);
                this._onWindowResize = null;
            }
            if (this._map) {
                try {
                    this._map.remove();
                } catch {
                    // Ignore cleanup error if DOM already detached
                }
            }
            this._map = null;
            this._tileLayer = null;
            this._marker = null;
            this._accuracyCircle = null;
            this._container = null;
            this._hasCentered = false;
        }
    }

    global.LeafletMap = LeafletMap;
})(window);

