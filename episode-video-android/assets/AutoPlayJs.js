(function(){try{
document.querySelectorAll('video').forEach(function(v){try{v.muted=true;var p=v.play();if(p&&p.catch)p.catch(function(){});}catch(e){}});
var sel=['.vjs-big-play-button','.jw-display-icon-display','.jw-icon-display','.plyr__control--overlaid','.art-control-play','.dplayer-mobile-play','.fp-play','.mejs__overlay-button','.play-button','.btn-play','.player-play','#play','#playbtn','.play','button[aria-label*="lay"]','button[title*="lay"]','[class*="play-btn"]','[class*="playButton"]','[class*="PlayButton"]'];
for(var i=0;i<sel.length;i++){var b=document.querySelector(sel[i]);if(b&&b.getBoundingClientRect().width>0){b.click();break;}}
if(window.jwplayer){try{var j=jwplayer();j.setMute(true);j.play();try{j.skipAd();}catch(e){}}catch(e){}}
var rxS=/^\s*(skip( ad| ads)?|passer( la pub| l'annonce)?|ignorer( la pub| l'annonce)?|skip\s*[>»›]+|fermer la pub|close ad)\s*[>»›]*\s*$/i;
document.querySelectorAll('button,a,div,span').forEach(function(b){if(b.children.length>2)return;var t=(b.innerText||'').trim();if(t.length>25||!rxS.test(t))return;var r=b.getBoundingClientRect();if(r.width>0&&r.height>0)b.click();});
document.querySelectorAll('.jw-skip,.videoAdUiSkipButton,.ytp-ad-skip-button,.vjs-ads-skip,[class*="skip-ad"],[class*="skipAd"],[class*="ad-skip"],[class*="skip_button"]').forEach(function(b){try{b.click();}catch(e){}});
document.querySelectorAll('video').forEach(function(v){try{var ad=(v.closest('[class*="ad-"],[class*="-ad"],[class*="ads"],[class*="preroll"],[class*="vast"],[id*="ad"]')||/vast|preroll|\/ads?\//i.test(v.currentSrc||''));if(ad&&isFinite(v.duration)&&v.duration>0&&v.duration<900)v.currentTime=v.duration-0.05;}catch(e){}});
}catch(e){}})();