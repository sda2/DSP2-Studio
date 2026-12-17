; Experimental fine delays after output routing, before output scaling.
; Signature X:$1FF, 12 lengths selected by table below; sum <= 500.
; State X:$3F4..3FF, packed sample buffers X:$200..3F3.
org $048b
move x:$1ff,a
cmp #>$444c59,a
jne finished
move #>lengths,r0
move #>$58,r1
move #>$200,r3
; r4/m4 are persistent Biquad state and must remain untouched.
move #>$3f4,r7
do #<$c,channels_done
move p:(r0)+,r2
nop
move x:(r2),a
cmp #<$0,a
jle skip
cmp #>$1f4,a
jgt skip
move a1,x1
move r3,b
add a,b
cmp #>$3f4,b
jgt skip
move x:(r7),a
cmp x1,a
jlt index_ok
clr a
index_ok: move a1,x0
move r3,a
add x0,a
move a1,r6
nop
move x:(r1),y0
move x:(r6),y1
move y0,x:(r6)
move y1,x:(r1)
move x0,a
add #<$1,a
move a1,x:(r7)
move b1,r3
skip: move (r1)+
move (r7)+
nop
channels_done:
finished: move #>$58,r1
rts
lengths:
dc $1e9
dc $1ea
dc $1eb
dc $1ef
dc $1f0
dc $1f1
dc $1f5
dc $1f6
dc $1f7
dc $1fb
dc $1fc
dc $1fd
