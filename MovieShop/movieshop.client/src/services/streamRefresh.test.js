import { describe, it, expect, vi } from "vitest";
import Hls from "hls.js";
import { createHlsUrlRefresh, attachMp4UrlRefresh } from "./streamRefresh";

class FakeVideo extends EventTarget {
    constructor() {
        super();
        this.currentTime = 0;
        this.paused = false;
        this.src = "";
        this.play = vi.fn(() => Promise.resolve());
    }
}

describe("createHlsUrlRefresh", () => {
    it("újratölti a lejátszási listát, és ugyanonnan folytatja", () => {
        const hls = new Hls();
        const video = new FakeVideo();
        const refresh = createHlsUrlRefresh(hls, video, "/api/Movie/1/hls/master.m3u8");

        video.currentTime = 7300; // két óránál hosszabb film vége felé
        expect(refresh()).toBe(true);
        expect(hls.loadSource).toHaveBeenCalledWith("/api/Movie/1/hls/master.m3u8");

        video.currentTime = 0; // az újratöltés az elejére tekerne
        hls.emit(Hls.Events.MANIFEST_PARSED);
        expect(video.currentTime).toBe(7300);
        expect(video.play).toHaveBeenCalled();
    });

    it("szünetelt lejátszást nem indít el", () => {
        const hls = new Hls();
        const video = new FakeVideo();
        video.paused = true;
        createHlsUrlRefresh(hls, video, "u")();
        hls.emit(Hls.Events.MANIFEST_PARSED);
        expect(video.play).not.toHaveBeenCalled();
    });

    it("legfeljebb háromszor próbálkozik; sikeres szegmensletöltés után a számláló nullázódik", () => {
        const hls = new Hls();
        const refresh = createHlsUrlRefresh(hls, new FakeVideo(), "u");
        expect([refresh(), refresh(), refresh(), refresh()]).toEqual([true, true, true, false]);

        hls.emit(Hls.Events.FRAG_LOADED);
        expect(refresh()).toBe(true);
    });
});

describe("attachMp4UrlRefresh", () => {
    it("hiba esetén friss címet kér, és ugyanonnan folytatja", async () => {
        const video = new FakeVideo();
        const fetchFreshUrl = vi.fn().mockResolvedValue("https://blob/new.mp4?sig=2");
        attachMp4UrlRefresh(video, fetchFreshUrl);

        video.currentTime = 3700;
        video.dispatchEvent(new Event("error"));
        await vi.waitFor(() => expect(video.src).toBe("https://blob/new.mp4?sig=2"));
        expect(video.currentTime).toBe(3700);
        expect(video.play).toHaveBeenCalled();
    });

    it("korlátozza a próbálkozásokat, lejátszáskor nullázza a számlálót, és leiratkozik", async () => {
        const video = new FakeVideo();
        const fetchFreshUrl = vi.fn().mockResolvedValue(null);
        const detach = attachMp4UrlRefresh(video, fetchFreshUrl, 2);

        for (let i = 0; i < 3; i++) video.dispatchEvent(new Event("error"));
        await vi.waitFor(() => expect(fetchFreshUrl).toHaveBeenCalledTimes(2));

        video.dispatchEvent(new Event("playing"));
        video.dispatchEvent(new Event("error"));
        await vi.waitFor(() => expect(fetchFreshUrl).toHaveBeenCalledTimes(3));

        detach();
        video.dispatchEvent(new Event("error"));
        await Promise.resolve();
        expect(fetchFreshUrl).toHaveBeenCalledTimes(3);
    });

    it("a hálózati hiba nem szakítja meg a lejátszót", async () => {
        const video = new FakeVideo();
        const fetchFreshUrl = vi.fn().mockRejectedValue(new Error("offline"));
        attachMp4UrlRefresh(video, fetchFreshUrl);
        video.dispatchEvent(new Event("error"));
        await vi.waitFor(() => expect(fetchFreshUrl).toHaveBeenCalled());
        expect(video.src).toBe("");
    });
});
