(function (global) {
    "use strict";

    /**
     * Persistent Voice Mode Controller for FRIDAY.
     * Supports user-controlled continuous conversation loop:
     * OFF -> LISTENING -> PROCESSING -> SPEAKING -> RETURNING_TO_LISTENING -> LISTENING
     * Prevents feedback loops by suspending speech recognition during PROCESSING/SPEAKING
     * and preserves Chat Mode + Location + Groq/MCP orchestrator unification.
     */
    const VoiceStates = Object.freeze({
        OFF: "OFF",
        LISTENING: "LISTENING",
        PROCESSING: "PROCESSING",
        SPEAKING: "SPEAKING",
        RETURNING_TO_LISTENING: "RETURNING_TO_LISTENING",
        ERROR: "ERROR"
    });

    function isMobileUserAgent() {
        const ua = global.navigator?.userAgent || "";
        return /Android|webOS|iPhone|iPad|iPod|BlackBerry|IEMobile|Opera Mini/i.test(ua);
    }

    global.initFridayVoiceController = function initFridayVoiceController(chatBridge) {
        const FV = global.FridayVoice;
        if (!FV || !chatBridge) return null;

        const masterToggleBtn = document.getElementById("voiceModeMasterToggle");
        const masterTogglePill = document.getElementById("voiceModeTogglePill");
        const voiceLiveHudEl = document.getElementById("voiceLiveHud");
        const voiceStatusBadge = document.getElementById("voiceStatusBadge");
        const voiceStatusSub = document.getElementById("voiceStatusSub");
        const voiceVisualizerCanvas = document.getElementById("voiceVisualizerCanvas");
        const voiceOrbContainer = document.getElementById("voiceOrbRing");
        const voiceTelemetryBadge = document.getElementById("voiceTelemetryBadge");
        const voiceTranscriptBox = document.getElementById("voiceTranscriptText");
        const voiceStopSpeakingBtn = document.getElementById("voiceStopSpeakingBtn");
        const voiceMuteBtn = document.getElementById("voiceMuteBtn");
        const voiceMuteLabel = document.getElementById("voiceMuteLabel");
        const voiceRetryMicBtn = document.getElementById("voiceRetryMicBtn");
        const voiceTurnOffBtn = document.getElementById("voiceTurnOffBtn");
        const voiceReplayBtn = document.getElementById("voiceReplayBtn");
        const voicePreferenceSelect = document.getElementById("voicePreferenceSelect");
        const voiceActiveNameLabel = document.getElementById("voiceActiveNameLabel");
        const voiceErrorBanner = document.getElementById("voiceErrorBanner");
        const voiceErrorText = document.getElementById("voiceErrorText");

        const stt = FV.createSpeechRecognitionService();
        const tts = FV.createTextToSpeechService();
        const visualizer = new FV.VoiceVisualizer(voiceVisualizerCanvas, voiceOrbContainer, voiceTelemetryBadge);

        let isVoiceModeEnabled = false;
        let isAudioMuted = false;
        let voiceState = VoiceStates.OFF;
        let recognitionSuspended = true;
        let isSubmittingRequest = false;
        let isStartingCycle = false;

        let activeCycleSeq = 0;
        let activeRequestSeq = 0;
        let lastSpokenText = "";
        let latestInterimTranscript = "";
        let consecutiveRecoveryCount = 0;

        let resumeTimer = null;
        let retryTimer = null;
        let ttsWatchdogTimer = null;
        let micPermissionGranted = false;
        let activeMicStream = null;

        if (tts.isSupported()) {
            tts.getVoicesAsync().then(() => {
                const chosen = tts.selectPreferredVoice({
                    preference: voicePreferenceSelect?.value || "female",
                    lang: "en"
                });
                if (voiceActiveNameLabel && chosen) {
                    voiceActiveNameLabel.textContent = `Voice: ${chosen.name}`;
                }
            });
        }

        function clearResumeTimer() {
            if (resumeTimer !== null) {
                clearTimeout(resumeTimer);
                resumeTimer = null;
            }
        }

        function clearRetryTimer() {
            if (retryTimer !== null) {
                clearTimeout(retryTimer);
                retryTimer = null;
            }
        }

        function clearTtsWatchdog() {
            if (ttsWatchdogTimer !== null) {
                clearTimeout(ttsWatchdogTimer);
                ttsWatchdogTimer = null;
            }
        }

        function clearAllTimers() {
            clearResumeTimer();
            clearRetryTimer();
            clearTtsWatchdog();
        }

        function releaseMicStream() {
            visualizer.detachAudioStream();
            if (activeMicStream) {
                try {
                    activeMicStream.getTracks().forEach(t => t.stop());
                } catch {}
                activeMicStream = null;
            }
        }

        function updateMasterSwitchUi() {
            if (masterToggleBtn) {
                masterToggleBtn.classList.toggle("is-on", isVoiceModeEnabled);
                masterToggleBtn.setAttribute("aria-checked", String(isVoiceModeEnabled));
            }
            if (masterTogglePill) {
                masterTogglePill.textContent = isVoiceModeEnabled ? "ON" : "OFF";
            }
            if (voiceLiveHudEl) {
                const showHud = isVoiceModeEnabled || (voiceErrorBanner && !voiceErrorBanner.classList.contains("d-none"));
                voiceLiveHudEl.classList.toggle("d-none", !showHud);
                voiceLiveHudEl.setAttribute("data-voice-state", voiceState);
            }
            if (voiceTurnOffBtn) {
                voiceTurnOffBtn.textContent = isVoiceModeEnabled ? "Turn OFF" : "Dismiss";
            }
        }

        function setVoiceState(nextState, customBadgeText = null, customSubText = null) {
            voiceState = nextState;

            const visualizerStateMap = {
                OFF: "IDLE",
                LISTENING: "LISTENING",
                PROCESSING: "PROCESSING",
                SPEAKING: "SPEAKING",
                RETURNING_TO_LISTENING: "PROCESSING",
                ERROR: "ERROR"
            };
            visualizer.setState(visualizerStateMap[nextState] || "IDLE");
            if (voiceLiveHudEl) {
                voiceLiveHudEl.setAttribute("data-voice-state", nextState);
            }

            const defaults = {
                OFF: {
                    badge: "● Voice Mode: OFF",
                    sub: "Turn VOICE MODE ON to speak continuously with FRIDAY.",
                    stopSpeakVisible: false
                },
                LISTENING: {
                    badge: "🎤 LISTENING",
                    sub: "Speak naturally — FRIDAY stays active across questions.",
                    stopSpeakVisible: false
                },
                PROCESSING: {
                    badge: "◉ THINKING",
                    sub: "Routing your request through FRIDAY...",
                    stopSpeakVisible: false
                },
                SPEAKING: {
                    badge: "🔊 SPEAKING",
                    sub: "Microphone paused while FRIDAY speaks to prevent echo.",
                    stopSpeakVisible: true
                },
                RETURNING_TO_LISTENING: {
                    badge: "↺ RESUMING MIC",
                    sub: "Returning to listening...",
                    stopSpeakVisible: false
                },
                ERROR: {
                    badge: "⚠ VOICE NOTICE",
                    sub: "Check voice message below.",
                    stopSpeakVisible: false
                }
            }[nextState] || {};

            if (voiceStatusBadge) {
                voiceStatusBadge.textContent = customBadgeText || defaults.badge || nextState;
            }
            if (voiceStatusSub) {
                voiceStatusSub.textContent = customSubText || defaults.sub || "";
            }
            if (voiceStopSpeakingBtn) {
                const showStop = Boolean(defaults.stopSpeakVisible);
                voiceStopSpeakingBtn.classList.toggle("d-none", !showStop);
                voiceStopSpeakingBtn.disabled = !showStop;
            }
            if (voiceReplayBtn) {
                voiceReplayBtn.disabled = !lastSpokenText || !tts.isSupported() || nextState === VoiceStates.PROCESSING;
            }

            updateMasterSwitchUi();
        }

        function showError(message, showRetryBtn = false) {
            const safe = String(message || "Voice mode encountered an issue.");
            if (voiceErrorBanner && voiceErrorText) {
                voiceErrorText.textContent = safe;
                voiceErrorBanner.classList.remove("d-none");
            }
            if (voiceRetryMicBtn) {
                voiceRetryMicBtn.classList.toggle("d-none", !showRetryBtn);
            }
            setVoiceState(VoiceStates.ERROR, "⚠ VOICE NOTICE", "Check voice notice below.");
        }

        function clearError() {
            if (voiceErrorBanner) {
                voiceErrorBanner.classList.add("d-none");
            }
            if (voiceErrorText) {
                voiceErrorText.textContent = "";
            }
            if (voiceRetryMicBtn) {
                voiceRetryMicBtn.classList.add("d-none");
            }
            updateMasterSwitchUi();
        }

        function renderTranscript(text, isInterim = false) {
            if (!voiceTranscriptBox) return;
            voiceTranscriptBox.textContent = text ? String(text) : "Listening for your voice...";
            voiceTranscriptBox.classList.toggle("is-interim", Boolean(isInterim));
            voiceTranscriptBox.classList.toggle("text-secondary", !text);
        }

        async function verifyMicrophonePermissionOnce() {
            if (micPermissionGranted && activeMicStream && activeMicStream.active) {
                return { granted: true, stream: activeMicStream };
            }

            const nav = global.navigator;
            if (!nav?.mediaDevices || typeof nav.mediaDevices.getUserMedia !== "function") {
                return { granted: true, stream: null };
            }

            try {
                const stream = await nav.mediaDevices.getUserMedia({ audio: true });
                micPermissionGranted = true;
                activeMicStream = stream;
                return { granted: true, stream };
            } catch (err) {
                const name = String(err?.name || "");
                if (name === "NotAllowedError" || name === "PermissionDeniedError" || name === "SecurityError") {
                    return {
                        granted: false,
                        denied: true,
                        message: "Microphone permission was denied. Allow microphone access in your browser settings, then retry or turn Voice Mode ON again."
                    };
                }
                if (name === "NotFoundError" || name === "DevicesNotFoundError") {
                    return {
                        granted: false,
                        denied: true,
                        message: "No microphone was detected on this device. Connect a microphone or use Text Chat."
                    };
                }
                return { granted: true, stream: null };
            }
        }

        function scheduleReturnToListening(delayMs = 380) {
            clearResumeTimer();
            if (!isVoiceModeEnabled) {
                setVoiceState(VoiceStates.OFF);
                return;
            }

            const expectedSeq = activeCycleSeq;
            setVoiceState(VoiceStates.RETURNING_TO_LISTENING);
            resumeTimer = setTimeout(() => {
                resumeTimer = null;
                if (!isVoiceModeEnabled || expectedSeq !== activeCycleSeq) return;
                startListeningCycle();
            }, delayMs);
        }

        function scheduleRecoverableRestart(delayMs = 350) {
            clearRetryTimer();
            if (!isVoiceModeEnabled) {
                setVoiceState(VoiceStates.OFF);
                return;
            }

            const expectedSeq = activeCycleSeq;
            retryTimer = setTimeout(() => {
                retryTimer = null;
                if (!isVoiceModeEnabled || expectedSeq !== activeCycleSeq) return;
                if (voiceState === VoiceStates.PROCESSING || voiceState === VoiceStates.SPEAKING) return;
                startListeningCycle();
            }, delayMs);
        }

        async function startListeningCycle() {
            if (!isVoiceModeEnabled || isStartingCycle || isSubmittingRequest) return;
            if (voiceState === VoiceStates.PROCESSING || voiceState === VoiceStates.SPEAKING) return;

            if (!stt.isSupported()) {
                isVoiceModeEnabled = false;
                showError("Speech recognition is not supported in this browser. Try Chrome or Edge over HTTPS / localhost, or use Text Chat.");
                return;
            }

            isStartingCycle = true;
            const cycleSeq = ++activeCycleSeq;
            clearAllTimers();

            try {
                // Ensure TTS is completely silent before opening the microphone
                tts.stop();

                if (!micPermissionGranted) {
                    const perm = await verifyMicrophonePermissionOnce();
                    if (!isVoiceModeEnabled || cycleSeq !== activeCycleSeq) {
                        if (perm.stream) releaseMicStream();
                        return;
                    }
                    if (!perm.granted) {
                        isVoiceModeEnabled = false;
                        releaseMicStream();
                        showError(perm.message, true);
                        return;
                    }
                }

                // On Android/mobile browsers, active getUserMedia can conflict with SpeechRecognition audio capture;
                // release live audio stream on mobile while keeping waveform state animations smooth.
                if (isMobileUserAgent()) {
                    releaseMicStream();
                } else if (activeMicStream && activeMicStream.active) {
                    await visualizer.attachMicStream(activeMicStream);
                }

                recognitionSuspended = false;
                latestInterimTranscript = "";
                clearError();
                renderTranscript("Listening...", true);
                setVoiceState(VoiceStates.LISTENING);

                const started = stt.start({
                    lang: "en-US",
                    interimResults: true,
                    continuous: false,
                    onInterim: (interim) => {
                        if (!isVoiceModeEnabled || recognitionSuspended || cycleSeq !== activeCycleSeq) return;
                        if (voiceState === VoiceStates.LISTENING) {
                            latestInterimTranscript = String(interim || "").trim();
                            renderTranscript(latestInterimTranscript || "Listening...", true);
                        }
                    },
                    onFinal: (finalTranscript) => {
                        if (!isVoiceModeEnabled || recognitionSuspended || cycleSeq !== activeCycleSeq) return;

                        // Immediately suspend mic recognition BEFORE processing/speaking to prevent self-hearing feedback loops
                        recognitionSuspended = true;
                        stt.abort();
                        visualizer.detachAudioStream();
                        latestInterimTranscript = "";

                        const clean = String(finalTranscript || "").trim();
                        if (!clean) {
                            if (isVoiceModeEnabled) scheduleRecoverableRestart(250);
                            return;
                        }

                        consecutiveRecoveryCount = 0;
                        renderTranscript(clean, false);
                        submitVoiceTranscript(clean);
                    },
                    onEndWithoutSpeech: () => {
                        if (!isVoiceModeEnabled || recognitionSuspended || isSubmittingRequest || cycleSeq !== activeCycleSeq) return;
                        // Normal silence pause: keep Voice Mode ON and automatically resume listening
                        scheduleRecoverableRestart(260);
                    },
                    onAborted: () => {
                        if (!isVoiceModeEnabled || recognitionSuspended || isSubmittingRequest || cycleSeq !== activeCycleSeq) return;
                        scheduleRecoverableRestart(350);
                    },
                    onEnd: () => {
                        if (!isVoiceModeEnabled || recognitionSuspended || isSubmittingRequest || cycleSeq !== activeCycleSeq) return;
                        scheduleRecoverableRestart(300);
                    },
                    onError: (errObj) => {
                        if (!isVoiceModeEnabled || recognitionSuspended || isSubmittingRequest || cycleSeq !== activeCycleSeq) return;

                        const code = String(errObj?.code || "error");
                        if (code === "permission-denied" || code === "unsupported") {
                            isVoiceModeEnabled = false;
                            recognitionSuspended = true;
                            releaseMicStream();
                            showError(errObj?.message || "Microphone access is required for Voice Mode.", true);
                            return;
                        }

                        if (code === "no-speech") {
                            // Silence is never an error in persistent Voice Mode
                            scheduleRecoverableRestart(250);
                            return;
                        }

                        // Recoverable transient error: auto-retry with bounded exponential backoff while keeping Voice Mode ON
                        consecutiveRecoveryCount++;
                        if (consecutiveRecoveryCount <= 5) {
                            const waitMs = Math.min(4000, 750 * consecutiveRecoveryCount);
                            setVoiceState(VoiceStates.ERROR, "⚠ RECONNECTING MIC", "Recovering voice listening...");
                            scheduleRecoverableRestart(waitMs);
                        } else {
                            // Pause cleanly after repeated hard failures to avoid hot CPU retry loops; keep HUD visible with Retry Mic
                            showError(errObj?.message || "Microphone recognition paused after repeated errors. Click Retry Mic to resume.", true);
                        }
                    }
                });

                if (!started && isVoiceModeEnabled && cycleSeq === activeCycleSeq) {
                    consecutiveRecoveryCount++;
                    if (consecutiveRecoveryCount <= 4) {
                        scheduleRecoverableRestart(800);
                    } else {
                        showError("Unable to start microphone recognition. Click Retry Mic or toggle Voice Mode.", true);
                    }
                }
            } finally {
                isStartingCycle = false;
            }
        }

        async function submitVoiceTranscript(transcriptText) {
            const text = String(transcriptText || "").trim();
            if (!text || isSubmittingRequest) {
                if (isVoiceModeEnabled && !isSubmittingRequest) {
                    scheduleReturnToListening(250);
                }
                return;
            }

            clearAllTimers();
            clearError();

            // Enforce hard recognition suspension before orchestrator & TTS
            recognitionSuspended = true;
            stt.abort();
            visualizer.detachAudioStream();

            isSubmittingRequest = true;
            const reqSeq = ++activeRequestSeq;
            setVoiceState(VoiceStates.PROCESSING);
            renderTranscript(text, false);

            let responseData;
            try {
                responseData = await chatBridge.sendPrompt(text, { inputMode: "voice" });
            } catch {
                responseData = {
                    isError: true,
                    message: "FRIDAY couldn't process that request right now.",
                    spokenSummary: "I couldn't process that request right now."
                };
            } finally {
                isSubmittingRequest = false;
            }

            if (reqSeq !== activeRequestSeq) return;

            // User may have switched Voice Mode OFF while request was in flight
            if (!isVoiceModeEnabled) {
                setVoiceState(VoiceStates.OFF);
                return;
            }

            const cleanedSpeech = FV.SpeechResponseCleaner.clean(responseData);
            if (cleanedSpeech) {
                lastSpokenText = cleanedSpeech;
            }

            if (isAudioMuted || !tts.isSupported() || !cleanedSpeech) {
                scheduleReturnToListening(320);
                return;
            }

            speakThenResume(cleanedSpeech);
        }

        function speakThenResume(speechText) {
            const cycleSeq = ++activeCycleSeq;
            recognitionSuspended = true;
            stt.abort();
            visualizer.detachAudioStream();
            setVoiceState(VoiceStates.SPEAKING);

            let finished = false;
            const finishPlayback = () => {
                if (finished) return;
                finished = true;
                clearTtsWatchdog();

                if (!isVoiceModeEnabled || cycleSeq !== activeCycleSeq) {
                    if (!isVoiceModeEnabled) setVoiceState(VoiceStates.OFF);
                    return;
                }

                // Transition cleanly back to LISTENING after speaker reverb decays
                scheduleReturnToListening(420);
            };

            // Watchdog prevents stuck SPEAKING state if mobile speechSynthesis drops onend event
            const maxSpeakWaitMs = Math.min(45000, Math.max(8500, speechText.length * 85 + 2500));
            clearTtsWatchdog();
            ttsWatchdogTimer = setTimeout(() => {
                tts.stop();
                finishPlayback();
            }, maxSpeakWaitMs);

            const pref = voicePreferenceSelect?.value || "female";
            tts.speak(speechText, {
                voicePreference: pref,
                lang: "en",
                onStart: (voiceName) => {
                    if (voiceActiveNameLabel && voiceName) {
                        voiceActiveNameLabel.textContent = `Voice: ${voiceName}`;
                    }
                },
                onEnd: finishPlayback,
                onError: () => {
                    // Playback blocked/failed -> keep Voice Mode ON and return cleanly to listening
                    finishPlayback();
                }
            });
        }

        function stopSpeaking() {
            clearTtsWatchdog();
            tts.stop();
            if (isVoiceModeEnabled) {
                // Keep Voice Mode ON and immediately return to LISTENING
                scheduleReturnToListening(260);
            } else {
                setVoiceState(VoiceStates.OFF);
            }
        }

        async function enableVoiceMode() {
            if (isVoiceModeEnabled) return;
            isVoiceModeEnabled = true;
            consecutiveRecoveryCount = 0;
            clearError();
            tts.unlockOnGesture?.();
            updateMasterSwitchUi();
            await startListeningCycle();
        }

        function disableVoiceMode() {
            isVoiceModeEnabled = false;
            recognitionSuspended = true;
            activeCycleSeq++;
            activeRequestSeq++;
            isSubmittingRequest = false;
            clearAllTimers();
            stt.abort();
            tts.stop();
            releaseMicStream();
            clearError();
            renderTranscript("Voice Mode is off.", false);
            setVoiceState(VoiceStates.OFF);
        }

        function toggleVoiceMode() {
            if (isVoiceModeEnabled) {
                disableVoiceMode();
            } else {
                enableVoiceMode();
            }
        }

        function toggleMute() {
            isAudioMuted = !isAudioMuted;
            if (voiceMuteBtn) {
                voiceMuteBtn.classList.toggle("is-muted", isAudioMuted);
                voiceMuteBtn.setAttribute("aria-pressed", String(isAudioMuted));
            }
            if (voiceMuteLabel) {
                voiceMuteLabel.textContent = isAudioMuted ? "Unmute Audio" : "Mute Audio";
            }
            if (isAudioMuted && voiceState === VoiceStates.SPEAKING) {
                stopSpeaking();
            }
        }

        // Event bindings
        masterToggleBtn?.addEventListener("click", toggleVoiceMode);
        voiceTurnOffBtn?.addEventListener("click", disableVoiceMode);
        voiceStopSpeakingBtn?.addEventListener("click", stopSpeaking);
        voiceMuteBtn?.addEventListener("click", toggleMute);

        voiceRetryMicBtn?.addEventListener("click", () => {
            consecutiveRecoveryCount = 0;
            clearError();
            isVoiceModeEnabled = true;
            tts.unlockOnGesture?.();
            startListeningCycle();
        });

        voiceReplayBtn?.addEventListener("click", () => {
            if (!lastSpokenText || voiceState === VoiceStates.PROCESSING) return;
            tts.unlockOnGesture?.();
            if (isVoiceModeEnabled) {
                speakThenResume(lastSpokenText);
            } else {
                // One-off replay when Voice Mode is OFF stays OFF afterward
                setVoiceState(VoiceStates.SPEAKING, "🔊 REPLAYING", "Replaying last spoken reply...");
                tts.speak(lastSpokenText, {
                    voicePreference: voicePreferenceSelect?.value || "female",
                    lang: "en",
                    onEnd: () => setVoiceState(VoiceStates.OFF),
                    onError: () => setVoiceState(VoiceStates.OFF)
                });
            }
        });

        voicePreferenceSelect?.addEventListener("change", () => {
            if (tts.isSupported()) {
                tts.getVoicesAsync().then(() => {
                    const chosen = tts.selectPreferredVoice({
                        preference: voicePreferenceSelect.value,
                        lang: "en"
                    });
                    if (voiceActiveNameLabel && chosen) {
                        voiceActiveNameLabel.textContent = `Voice: ${chosen.name}`;
                    }
                });
            }
        });

        global.addEventListener("pagehide", () => {
            disableVoiceMode();
        });

        setVoiceState(VoiceStates.OFF);

        return {
            enableVoiceMode,
            disableVoiceMode,
            toggleVoiceMode,
            stopSpeaking,
            toggleMute,
            submitVoiceTranscript,
            isEnabled: () => isVoiceModeEnabled,
            isMuted: () => isAudioMuted,
            getState: () => voiceState
        };
    };
})(window);
