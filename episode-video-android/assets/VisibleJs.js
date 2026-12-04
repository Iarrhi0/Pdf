(function(){try{var D=Document.prototype;
Object.defineProperty(D,'hidden',{get:function(){return false;},configurable:true});
Object.defineProperty(D,'webkitHidden',{get:function(){return false;},configurable:true});
Object.defineProperty(D,'visibilityState',{get:function(){return 'visible';},configurable:true});
Object.defineProperty(D,'webkitVisibilityState',{get:function(){return 'visible';},configurable:true});
D.hasFocus=function(){return true;};
var ae=EventTarget.prototype.addEventListener;EventTarget.prototype.addEventListener=function(t,f,o){if(t==='visibilitychange'||t==='webkitvisibilitychange'||(t==='blur'||t==='pagehide')&&this===window)return;return ae.call(this,t,f,o);};
}catch(e){}})();