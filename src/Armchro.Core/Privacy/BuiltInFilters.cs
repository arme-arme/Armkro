namespace Armchro.Core.Privacy;

/// <summary>
/// Small rule sets compiled into the browser so blocking works on first launch and offline,
/// before the downloadable lists are fetched. Kept deliberately conservative: only domains whose
/// sole purpose is advertising or cross-site tracking.
/// </summary>
public static class BuiltInFilters
{
    public const string Ads = """
        ! Armchro essentials: advertising
        ||doubleclick.net^
        ||googlesyndication.com^
        ||googleadservices.com^
        ||adservice.google.com^
        ||pagead2.googlesyndication.com^
        ||adnxs.com^
        ||adsrvr.org^
        ||amazon-adsystem.com^
        ||criteo.com^
        ||criteo.net^
        ||taboola.com^
        ||outbrain.com^
        ||rubiconproject.com^
        ||pubmatic.com^
        ||openx.net^
        ||casalemedia.com^
        ||moatads.com^
        ||adform.net^
        ||smartadserver.com^
        ||yieldmo.com^
        ||sharethrough.com^
        ||33across.com^
        ||teads.tv^
        ||media.net^
        ||revcontent.com^
        ||mgid.com^
        ||popads.net^
        ||propellerads.com^
        ||exoclick.com^
        ||zedo.com^
        ||adcolony.com^
        ||bidswitch.net^
        ||contextweb.com^
        ||indexww.com^
        ||lijit.com^
        ||sovrn.com^
        ||spotxchange.com^
        ||springserve.com^
        ||adroll.com^
        ||serving-sys.com^
        ||3lift.com^
        ||gumgum.com^
        ||adsafeprotected.com^
        ||ads-twitter.com^
        ||ads.linkedin.com^
        ||ad.doubleclick.net^
        /pagead/js/adsbygoogle.js
        """;

    public const string Trackers = """
        ! Armchro essentials: tracking
        ||google-analytics.com^
        ||analytics.google.com^
        ||ssl.google-analytics.com^
        ||scorecardresearch.com^
        ||quantserve.com^
        ||quantcount.com^
        ||hotjar.com^
        ||hotjar.io^
        ||mouseflow.com^
        ||fullstory.com^
        ||crazyegg.com^
        ||clarity.ms^
        ||bat.bing.com^
        ||analytics.tiktok.com^
        ||analytics.twitter.com^
        ||static.ads-twitter.com^
        ||px.ads.linkedin.com^
        ||snap.licdn.com^
        ||chartbeat.com^
        ||chartbeat.net^
        ||omtrdc.net^
        ||demdex.net^
        ||everesttech.net^
        ||krxd.net^
        ||bluekai.com^
        ||exelator.com^
        ||rlcdn.com^
        ||agkn.com^
        ||adsymptotic.com^
        ||mathtag.com^
        ||tapad.com^
        ||id5-sync.com^
        ||bounceexchange.com^
        ||app-measurement.com^
        ||branch.io^$third-party
        ||mixpanel.com^$third-party
        ||api.segment.io^$third-party
        ||cdn.segment.com^$third-party
        ||amplitude.com^$third-party
        ||heapanalytics.com^
        ||bam.nr-data.net^
        ||stats.wp.com^$third-party
        ||connect.facebook.net/*/fbevents.js
        ||facebook.com/tr^
        ||facebook.com/tr/
        """;
}
