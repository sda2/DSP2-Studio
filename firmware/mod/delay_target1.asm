; Experimental group delay. Linear addressing, 3 SRAM bytes/sample.
; Y:$AC..AF = samples, Y:$B6 = explicit enable signature $444C59.
; Y:$9E..A1 are write pointers, initialized by original P:$149 table.
org $0282
move y:$b6,a
cmp #>$444c59,a
jne $0363
move #>$8,r3
move #>$9e,r6
move #>$ac,r7
move #>$2000,y1
do #<$4,groups_done
move y:(r6),r0
move y:(r7)+,a
cmp #<$0,a
jlt invalid
cmp #>$aa9,a
jle valid
invalid: clr a
valid: move a1,x0
asl a
add x0,a
move r0,b
sub a,b
cmp y1,b
jge read_ok
add #>$1ffe,b
read_ok: move b1,r1
; Write first: length 0 reads the just-written input, bit-exact.
move x:(r3),b
asr #16,b,b
move b1,x:(r0)+
move x:(r3),b
asr #8,b,b
move b1,x:(r0)+
move x:(r3),x0
move x0,x:(r0)+
; The physical SRAM returns the low eight data bits.
move x:(r1)+,a
and #>$ff,a
asl #8,a,a
move x:(r1)+,b
and #>$ff,b
move b1,x0
or x0,a
asl #8,a,a
move x:(r1),b
and #>$ff,b
move b1,x0
or x0,a
move a1,x:(r3)+
move y1,a
add #>$1ffe,a
move r0,b
cmp a,b
jlt write_ok
move y1,r0
write_ok: move r0,y:(r6)+
move y1,a
add #>$2000,a
move a1,y1
nop
groups_done: jmp $0363
