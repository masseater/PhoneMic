class Pack extends AudioWorkletProcessor{
 constructor(){super();this.b=new Int16Array(Math.round(sampleRate/50));this.i=0}
 process(inputs){
  const ch=inputs[0]?.[0]
  if(ch)for(const v of ch){
   this.b[this.i++]=Math.min(32767,Math.max(-32768,v*32768))
   if(this.i===this.b.length){this.port.postMessage(this.b.buffer);this.i=0}
  }
  return true
 }
}
registerProcessor('pack',Pack)
