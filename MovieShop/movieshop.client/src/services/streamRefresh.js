import Hls from "hls.js";

/**
 * A lejátszási címek időkorlátos, aláírt (SAS) URL-ek: a szegmenseké 2, az eredeti
 * MP4-é 1 óra múlva lejár. Egy hosszabb film vagy egy hosszú szünet után a lejárt
 * címre érkező kérés hibát ad. Ilyenkor a lejátszó friss címeket kér a szervertől,
 * és ugyanonnan folytatja a lejátszást.
 */

/**
 * HLS: végzetes hálózati hibánál a lejátszási listát újratölti (a szerver új SAS-címeket
 * ad a szegmensekre), majd az előző pozícióra ugrik. Legfeljebb `maxRetries`-szer
 * próbálkozik; a számláló minden sikeresen letöltött szegmensnél nullázódik.
 * Visszatérési érték: a hibakezelő, amely `true`-t ad, ha a hibát kezelte.
 */
export function createHlsUrlRefresh(hls, video, url, maxRetries = 3) {
    let retries = 0;
    hls.on(Hls.Events.FRAG_LOADED, () => {
        retries = 0;
    });

    return function handleNetworkError() {
        if (retries >= maxRetries) return false;
        retries += 1;
        const position = video.currentTime;
        const wasPlaying = !video.paused;
        hls.loadSource(url);
        hls.once(Hls.Events.MANIFEST_PARSED, () => {
            video.currentTime = position;
            if (wasPlaying) video.play().catch(() => {});
        });
        return true;
    };
}

/**
 * MP4: a videóelem hibájánál újra lekéri a lejátszási címet (`fetchFreshUrl`),
 * és az új címmel ugyanonnan folytatja. Visszatérési érték: a leiratkozó függvény.
 */
export function attachMp4UrlRefresh(video, fetchFreshUrl, maxRetries = 2) {
    let retries = 0;

    const onError = async () => {
        if (retries >= maxRetries) return;
        retries += 1;
        const position = video.currentTime;
        try {
            const url = await fetchFreshUrl();
            if (!url) return;
            video.src = url;
            video.currentTime = position;
            video.play().catch(() => {});
        } catch {
            // a következő hiba újra próbálkozhat, amíg el nem fogy a keret
        }
    };
    const onPlaying = () => {
        retries = 0;
    };

    video.addEventListener("error", onError);
    video.addEventListener("playing", onPlaying);
    return () => {
        video.removeEventListener("error", onError);
        video.removeEventListener("playing", onPlaying);
    };
}
