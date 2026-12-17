// LuminaUI.Video.Browser HTML5 <video> + WebGL2 / Canvas 2D interop module.

let nextPlayerId = 1;
const players = new Map();
let dotnetExports = null;
let exportsPromise = null;

function resolveGL() {
    const g = globalThis;
    return (g.Module ?? g.getDotnetRuntime?.(0)?.Module)?.GL ?? g.AvaloniaGL ?? g.SkiaSharpGL ?? null;
}

async function ensureExports() {
    if (dotnetExports) return dotnetExports;
    if (!exportsPromise) {
        exportsPromise = (async () => {
            const runtime = globalThis.getDotnetRuntime?.(0);
            if (!runtime) return null;
            const exports = await runtime.getAssemblyExports("LuminaUI.Video.Browser.dll");
            dotnetExports = exports?.LuminaUI?.Video?.Browser?.BrowserVideoInterop ?? null;
            return dotnetExports;
        })().catch(() => null);
    }
    return await exportsPromise;
}

function notifyEvent(id, kind, detail) {
    const exp = dotnetExports;
    if (exp) {
        try { exp.OnJsEvent(id, kind, detail ?? ""); } catch { /* ignore reentrant teardown */ }
    } else {
        ensureExports().then(e => {
            if (e && players.has(id)) {
                try { e.OnJsEvent(id, kind, detail ?? ""); } catch { }
            }
        });
    }
}

function getPlayer(id) {
    return players.get(id) ?? null;
}

function registerFrameCallback(entry) {
    if (entry.disposed) return;
    const video = entry.video;
    if (typeof video.requestVideoFrameCallback === "function") {
        entry.rvfcId = video.requestVideoFrameCallback(() => {
            entry.rvfcId = 0;
            if (entry.disposed) return;
            entry.frameDirty = true;
            entry.hasFrame = video.readyState >= 2 && video.videoWidth > 0 && video.videoHeight > 0;
            notifyEvent(entry.id, "frame", "");
            if (!video.paused && !video.ended) {
                registerFrameCallback(entry);
            }
        });
    }
}

function cancelFrameCallback(entry) {
    if (entry.rvfcId && typeof entry.video.cancelVideoFrameCallback === "function") {
        try { entry.video.cancelVideoFrameCallback(entry.rvfcId); } catch { }
    }
    entry.rvfcId = 0;
}

function deleteWebGlTexture(entry) {
    if (!entry.glTexId) return;
    const glObj = resolveGL();
    const ctx = glObj?.currentContext?.GLctx;
    if (ctx && entry.glTex) {
        try { ctx.deleteTexture(entry.glTex); } catch { }
    }
    if (glObj?.textures && entry.glTexId < glObj.textures.length) {
        glObj.textures[entry.glTexId] = null;
    }
    entry.glTex = null;
    entry.glTexId = 0;
    entry.glTexWidth = 0;
    entry.glTexHeight = 0;
}

export function createPlayer() {
    ensureExports();
    const id = nextPlayerId++;
    const video = document.createElement("video");
    video.playsInline = true;
    video.setAttribute("playsinline", "");
    video.setAttribute("webkit-playsinline", "");
    video.preload = "metadata";
    video.controls = false;
    video.crossOrigin = "anonymous";
    // Keep a 1x1 practically-invisible element attached to the document so Chromium does not
    // classify the video as offscreen and throttle requestVideoFrameCallback / drop decoded frames.
    video.style.position = "fixed";
    video.style.left = "0";
    video.style.top = "0";
    video.style.width = "1px";
    video.style.height = "1px";
    video.style.opacity = "0.001";
    video.style.pointerEvents = "none";
    video.style.zIndex = "-1";
    video.setAttribute("aria-hidden", "true");
    video.tabIndex = -1;
    (document.body ?? document.documentElement)?.appendChild(video);

    const entry = {
        id,
        video,
        disposed: false,
        hasFrame: false,
        frameDirty: false,
        lastUploadedTime: -1,
        hasRvfc: typeof video.requestVideoFrameCallback === "function",
        rvfcId: 0,
        glTex: null,
        glTexId: 0,
        glTexWidth: 0,
        glTexHeight: 0,
        canvas: null,
        ctx2d: null,
        ownedBlobUrl: null,
        lastError: "",
        corsError: false,
    };

    video.addEventListener("loadedmetadata", () => {
        if (entry.disposed) return;
        notifyEvent(id, "metadata", "");
    });
    video.addEventListener("loadeddata", () => {
        if (entry.disposed) return;
        entry.hasFrame = video.videoWidth > 0 && video.videoHeight > 0;
        entry.frameDirty = entry.hasFrame;
        notifyEvent(id, "loadeddata", "");
    });
    video.addEventListener("canplay", () => {
        if (entry.disposed) return;
        entry.hasFrame = video.videoWidth > 0 && video.videoHeight > 0;
        entry.frameDirty = entry.hasFrame;
        notifyEvent(id, "canplay", "");
    });
    video.addEventListener("playing", () => {
        if (entry.disposed) return;
        entry.hasFrame = video.videoWidth > 0 && video.videoHeight > 0;
        entry.frameDirty = entry.hasFrame;
        registerFrameCallback(entry);
        notifyEvent(id, "playing", "");
    });
    video.addEventListener("pause", () => {
        if (entry.disposed) return;
        cancelFrameCallback(entry);
        notifyEvent(id, "pause", "");
    });
    video.addEventListener("waiting", () => {
        if (entry.disposed) return;
        notifyEvent(id, "waiting", "");
    });
    video.addEventListener("seeking", () => {
        if (entry.disposed) return;
        notifyEvent(id, "seeking", "");
    });
    video.addEventListener("seeked", () => {
        if (entry.disposed) return;
        entry.hasFrame = video.readyState >= 2 && video.videoWidth > 0 && video.videoHeight > 0;
        entry.frameDirty = entry.hasFrame;
        notifyEvent(id, "seeked", "");
    });
    video.addEventListener("ended", () => {
        if (entry.disposed) return;
        cancelFrameCallback(entry);
        notifyEvent(id, "ended", "");
    });
    video.addEventListener("progress", () => {
        if (entry.disposed) return;
        notifyEvent(id, "progress", "");
    });
    video.addEventListener("durationchange", () => {
        if (entry.disposed) return;
        notifyEvent(id, "durationchange", "");
    });
    video.addEventListener("error", () => {
        if (entry.disposed) return;
        const err = video.error;
        const code = err ? err.code : 0;
        const msg = err?.message || "";
        notifyEvent(id, "error", `${code}|${msg}`);
    });

    players.set(id, entry);
    return id;
}

export function setSource(id, url, isOwnedBlob) {
    const entry = getPlayer(id);
    if (!entry) return;
    const video = entry.video;
    cancelFrameCallback(entry);
    entry.hasFrame = false;
    entry.frameDirty = false;
    entry.lastUploadedTime = -1;
    entry.corsError = false;
    entry.lastError = "";

    if (entry.ownedBlobUrl && entry.ownedBlobUrl !== url) {
        try { URL.revokeObjectURL(entry.ownedBlobUrl); } catch { }
        entry.ownedBlobUrl = null;
    }

    video.pause();
    if (!url) {
        video.removeAttribute("src");
        video.load();
        return;
    }

    if (isOwnedBlob) {
        entry.ownedBlobUrl = url;
    }

    if (url.startsWith("blob:") || url.startsWith("data:")) {
        video.removeAttribute("crossorigin");
    } else {
        video.crossOrigin = "anonymous";
    }
    video.src = url;
    video.load();
}

export function createBlobUrl(bytes, mimeType) {
    const copy = new Uint8Array(bytes.length);
    copy.set(bytes);
    const blob = new Blob([copy], { type: mimeType || "video/mp4" });
    return URL.createObjectURL(blob);
}

export function revokeBlobUrl(url) {
    if (!url) return;
    try { URL.revokeObjectURL(url); } catch { }
}

export function play(id) {
    const entry = getPlayer(id);
    if (!entry) return;
    try {
        const promise = entry.video.play();
        if (promise && typeof promise.catch === "function") {
            promise.catch(err => {
                if (entry.disposed) return;
                const name = err?.name || "Error";
                const message = err?.message || String(err);
                // Ignore AbortError caused by rapid Pause()/Source change while Play() promise was pending.
                if (name === "AbortError") return;
                notifyEvent(id, "playerror", `${name}|${message}`);
            });
        }
    } catch (err) {
        notifyEvent(id, "playerror", `${err?.name || "Error"}|${err?.message || String(err)}`);
    }
}

export function pause(id) {
    const entry = getPlayer(id);
    if (!entry) return;
    cancelFrameCallback(entry);
    entry.video.pause();
}

export function seek(id, seconds) {
    const entry = getPlayer(id);
    if (!entry) return;
    if (Number.isFinite(seconds) && seconds >= 0) {
        entry.video.currentTime = seconds;
    }
}

export function setVolume(id, volume) {
    const entry = getPlayer(id);
    if (!entry) return;
    entry.video.volume = Math.max(0, Math.min(1, volume));
}

export function setMuted(id, muted) {
    const entry = getPlayer(id);
    if (!entry) return;
    entry.video.muted = !!muted;
}

export function setPlaybackRate(id, rate) {
    const entry = getPlayer(id);
    if (!entry) return;
    entry.video.playbackRate = Math.max(0.25, Math.min(4.0, rate));
}

export function setLoop(id, looping) {
    const entry = getPlayer(id);
    if (!entry) return;
    entry.video.loop = !!looping;
}

export function getPosition(id) {
    const entry = getPlayer(id);
    if (!entry) return 0;
    const t = entry.video.currentTime;
    return Number.isFinite(t) && t >= 0 ? t : 0;
}

export function getDuration(id) {
    const entry = getPlayer(id);
    if (!entry) return -1;
    const d = entry.video.duration;
    return Number.isFinite(d) && d > 0 ? d : -1;
}

export function getBufferingProgress(id) {
    const entry = getPlayer(id);
    if (!entry) return 0;
    const video = entry.video;
    const duration = video.duration;
    if (!Number.isFinite(duration) || duration <= 0) return 0;
    const buffered = video.buffered;
    if (!buffered || buffered.length === 0) return 0;
    const pos = Number.isFinite(video.currentTime) ? video.currentTime : 0;
    let end = 0;
    for (let i = 0; i < buffered.length; i++) {
        if (buffered.start(i) <= pos + 0.5 && buffered.end(i) > end) {
            end = buffered.end(i);
        }
    }
    if (end === 0) {
        end = buffered.end(buffered.length - 1);
    }
    return Math.max(0, Math.min(1, end / duration));
}

export function getVideoWidth(id) {
    const entry = getPlayer(id);
    return entry ? (entry.video.videoWidth | 0) : 0;
}

export function getVideoHeight(id) {
    const entry = getPlayer(id);
    return entry ? (entry.video.videoHeight | 0) : 0;
}

export function isSeekable(id) {
    const entry = getPlayer(id);
    if (!entry) return false;
    const seekable = entry.video.seekable;
    if (seekable && seekable.length > 0) {
        return seekable.end(seekable.length - 1) > seekable.start(0);
    }
    const d = entry.video.duration;
    return Number.isFinite(d) && d > 0;
}

export function getReadyState(id) {
    const entry = getPlayer(id);
    return entry ? (entry.video.readyState | 0) : 0;
}

export function isPaused(id) {
    const entry = getPlayer(id);
    return entry ? !!entry.video.paused : true;
}

export function isEnded(id) {
    const entry = getPlayer(id);
    return entry ? !!entry.video.ended : false;
}

export function hasFrame(id) {
    const entry = getPlayer(id);
    if (!entry) return false;
    const v = entry.video;
    return v.readyState >= 2 && v.videoWidth > 0 && v.videoHeight > 0;
}

export function hasRvfc(id) {
    const entry = getPlayer(id);
    return entry ? !!entry.hasRvfc : false;
}

// Uploads the current <video> frame directly into an Emscripten-registered WebGL2 texture on the GPU.
// Returns:
//   > 0 : Emscripten GL texture ID ready for Skia GRBackendTexture
//     0 : no frame available yet
//    -1 : WebGL2 context unavailable (caller should use Canvas 2D CPU fallback)
//    -2 : SecurityError (CORS blocked pixel upload)
//    -3 : other WebGL error (see getLastError)
// Sets entry.lastUploadPerformed so C# knows whether Skia GL state needs resetting.
export function uploadFrameToWebGl(id) {
    const entry = getPlayer(id);
    if (!entry || entry.disposed) return 0;
    entry.lastUploadPerformed = false;
    const video = entry.video;
    if (video.readyState < 2 || video.videoWidth <= 0 || video.videoHeight <= 0) return 0;

    const glObj = resolveGL();
    const ctx = glObj?.currentContext?.GLctx;
    if (!glObj || !ctx || !glObj.textures) return -1;

    try {
        let allocatedNew = false;
        if (!entry.glTex || !entry.glTexId || glObj.textures[entry.glTexId] !== entry.glTex) {
            deleteWebGlTexture(entry);
            const tex = ctx.createTexture();
            if (!tex) {
                entry.lastError = "WebGL createTexture returned null.";
                return -3;
            }
            const texId = typeof glObj.getNewId === "function"
                ? glObj.getNewId(glObj.textures)
                : glObj.textures.length;
            tex.name = texId;
            glObj.textures[texId] = tex;
            entry.glTex = tex;
            entry.glTexId = texId;
            entry.frameDirty = true;
            allocatedNew = true;
        }

        const sizeChanged = entry.glTexWidth !== video.videoWidth || entry.glTexHeight !== video.videoHeight;
        const timeAdvanced = !entry.hasRvfc && !video.paused && video.currentTime !== entry.lastUploadedTime;
        const needsUpload = allocatedNew || sizeChanged || entry.frameDirty || timeAdvanced;

        if (needsUpload) {
            ctx.bindTexture(ctx.TEXTURE_2D, entry.glTex);
            if (allocatedNew || sizeChanged) {
                ctx.texParameteri(ctx.TEXTURE_2D, ctx.TEXTURE_MIN_FILTER, ctx.LINEAR);
                ctx.texParameteri(ctx.TEXTURE_2D, ctx.TEXTURE_MAG_FILTER, ctx.LINEAR);
                ctx.texParameteri(ctx.TEXTURE_2D, ctx.TEXTURE_WRAP_S, ctx.CLAMP_TO_EDGE);
                ctx.texParameteri(ctx.TEXTURE_2D, ctx.TEXTURE_WRAP_T, ctx.CLAMP_TO_EDGE);
            }
            ctx.pixelStorei(ctx.UNPACK_FLIP_Y_WEBGL, false);
            ctx.pixelStorei(ctx.UNPACK_PREMULTIPLY_ALPHA_WEBGL, true);
            if (allocatedNew || sizeChanged) {
                const internalFormat = typeof WebGL2RenderingContext !== "undefined" && ctx instanceof WebGL2RenderingContext
                    ? ctx.RGBA8
                    : ctx.RGBA;
                ctx.texImage2D(ctx.TEXTURE_2D, 0, internalFormat, ctx.RGBA, ctx.UNSIGNED_BYTE, video);
            } else {
                ctx.texSubImage2D(ctx.TEXTURE_2D, 0, 0, 0, ctx.RGBA, ctx.UNSIGNED_BYTE, video);
            }
            ctx.pixelStorei(ctx.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);

            entry.glTexWidth = video.videoWidth;
            entry.glTexHeight = video.videoHeight;
            entry.lastUploadedTime = video.currentTime;
            entry.frameDirty = false;
            entry.lastUploadPerformed = true;
        }

        return entry.glTexId;
    } catch (err) {
        if (err && (err.name === "SecurityError" || String(err).includes("SecurityError"))) {
            entry.corsError = true;
            entry.lastError = err.message || "Cross-origin video blocked by CORS policy.";
            return -2;
        }
        entry.lastError = err?.message || String(err);
        return -3;
    }
}

export function wasLastUploadPerformed(id) {
    const entry = getPlayer(id);
    return entry ? !!entry.lastUploadPerformed : false;
}

export function releaseWebGlTexture(id) {
    const entry = getPlayer(id);
    if (!entry) return;
    deleteWebGlTexture(entry);
}

// CPU fallback: copies current frame into an RGBA Uint8Array (length = width * height * 4),
// or returns null if no frame yet. Throws/sets lastError on SecurityError.
export function copyFrameRgba(id, maxWidth, maxHeight) {
    const entry = getPlayer(id);
    if (!entry || entry.disposed) return null;
    const video = entry.video;
    if (video.readyState < 2 || video.videoWidth <= 0 || video.videoHeight <= 0) return null;

    let w = video.videoWidth | 0;
    let h = video.videoHeight | 0;
    if (maxWidth > 0 && maxHeight > 0 && (w > maxWidth || h > maxHeight)) {
        const scale = Math.min(maxWidth / w, maxHeight / h);
        w = Math.max(1, Math.round(w * scale));
        h = Math.max(1, Math.round(h * scale));
    }

    try {
        if (!entry.canvas) {
            entry.canvas = document.createElement("canvas");
            entry.ctx2d = entry.canvas.getContext("2d", { willReadFrequently: true });
        }
        if (!entry.ctx2d) return null;
        if (entry.canvas.width !== w || entry.canvas.height !== h) {
            entry.canvas.width = w;
            entry.canvas.height = h;
        }
        entry.ctx2d.drawImage(video, 0, 0, w, h);
        const imageData = entry.ctx2d.getImageData(0, 0, w, h);
        entry.glTexWidth = w;
        entry.glTexHeight = h;
        entry.frameDirty = false;
        return new Uint8Array(imageData.data.buffer, imageData.data.byteOffset, imageData.data.byteLength);
    } catch (err) {
        if (err && (err.name === "SecurityError" || String(err).includes("SecurityError"))) {
            entry.corsError = true;
            entry.lastError = err.message || "Cross-origin video blocked by CORS policy.";
            return null;
        }
        entry.lastError = err?.message || String(err);
        return null;
    }
}

export function getLastFrameWidth(id) {
    const entry = getPlayer(id);
    return entry ? (entry.glTexWidth | 0) : 0;
}

export function getLastFrameHeight(id) {
    const entry = getPlayer(id);
    return entry ? (entry.glTexHeight | 0) : 0;
}

export function isCorsError(id) {
    const entry = getPlayer(id);
    return entry ? !!entry.corsError : false;
}

export function getLastError(id) {
    const entry = getPlayer(id);
    return entry ? (entry.lastError || "") : "";
}

export function disposePlayer(id) {
    const entry = players.get(id);
    if (!entry) return;
    entry.disposed = true;
    players.delete(id);
    cancelFrameCallback(entry);
    deleteWebGlTexture(entry);
    try {
        entry.video.pause();
        entry.video.removeAttribute("src");
        entry.video.load();
        entry.video.remove();
    } catch { }
    if (entry.ownedBlobUrl) {
        try { URL.revokeObjectURL(entry.ownedBlobUrl); } catch { }
        entry.ownedBlobUrl = null;
    }
    entry.canvas = null;
    entry.ctx2d = null;
}

export function setDocumentFullscreen(enabled) {
    try {
        if (enabled) {
            if (!document.fullscreenElement && document.documentElement?.requestFullscreen) {
                document.documentElement.requestFullscreen().catch(() => { });
            }
        } else if (document.fullscreenElement && document.exitFullscreen) {
            document.exitFullscreen().catch(() => { });
        }
    } catch { }
}
