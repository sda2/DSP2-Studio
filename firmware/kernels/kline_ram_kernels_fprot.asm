; Experimental HCS12 RAM kernel pair, variant without CCR.X check, FPROT D7 or C7. NOT APPROVED FOR HARDWARE.
; Original loader ABI: CALL -> JMP entry -> RTC. Shared helpers use JSR/RTS.
; All code executes in RAM. No FPROT/FSEC/EEPROM writes.
; Register base 2000, 4 MHz oscillator, FCLKDIV already loaded as 94.
; COPCTL must be 45 (non-windowed). MCU/mask/timing still require bench proof.
; Stack: CCR, X, Y, PPAGE, FCNFG saved = 7 bytes.
; Thus original count SP+3 -> SP+10; original address SP+4 -> SP+11.
; Scratch 1936..193E is outside the two executable/CRC regions.
CMD equ $1936
PAGE equ $1937
COUNT equ $1938
FAULT equ $1939
LIMIT equ $193A
DATA equ $193C

org $1800
erase_entry:
    pshc
    sei
    pshx
    pshy
    ldaa $2030
    psha
    ldaa $2103
    psha
    jsr preflight
    cmpb #0
    bne erase_fail
    ldaa #$40
    staa CMD
    ; Invalidate marker sector FIRST; erase it exactly once.
    ldaa #$3F
    staa PAGE
    ldx #$9E00
    jsr select_bank
    jsr erase_sector
    cmpb #0
    bne erase_fail
    ldaa #$38
    staa PAGE
erase_page:
    ldx #$8000
    ldd #$C000
    ldaa PAGE
    cmpa #$3F
    bne full_page
    ldd #$9E00
    bra set_limit
full_page:
    ldd #$C000
set_limit:
    std LIMIT
    jsr select_bank
erase_next:
    jsr erase_sector
    cmpb #0
    bne erase_fail
    cpx LIMIT
    bcs erase_next
    inc PAGE
    ldaa PAGE
    cmpa #$40
    bne erase_page
    ldab #1
    jmp restore
erase_fail:
    clrb
    jmp restore

erase_sector:
    ldd #$FFFF
    jsr command
    cmpb #0
    bne sector_return
    ldy #$100
blank_loop:
    ldd 0,x
    cpd #$FFFF
    bne bad
    leax 2,x
    dey
    bne blank_loop
    clrb
sector_return:
    rts

preflight:
    clr FAULT
    ; Variante 02.12.2026: KEINE Pruefung von CCR.X. Die Anwendung gibt XIRQ in
    ; 3F:C75A (Task C740, DSP-Laden) frei; X laesst sich per Software nicht
    ; wieder setzen. Mit X-Pruefung lehnt der Kernel jeden Einstieg aus der
    ; laufenden Anwendung (1C 31) ab. Restrisiko: ein XIRQ waehrend eines
    ; Flashkommandos in Block 0 (Seiten 3C-3F) holt den Vektor FFF4 aus dem
    ; beschaeftigten Block. Der Loader beantwortet XIRQ mit RTI (E213/E21D).
    ldaa $2100
    cmpa #$94
    bne bad
    ldaa $203C
    cmpa #$45
    bne bad
    ; Require the observed protection configuration in both target blocks.
    ldaa #1
    staa $2103
    ldaa $2104
    cmpa #$FF
    bne bad
    ldaa $2105
    anda #$C0
    cmpa #$C0
    bne bad
    clra
    staa $2103
    ldaa $2104
    ; Block 0 (pages 3C-3F): D7 = E000-FFFF protected (9.138.102 CI03),
    ; C7 = F800-FFFF protected (9.125.751 CI02, variant 03.12.2026). Both keep
    ; the application erase range 3F:8000-9FFF (CPU C000-DFFF) unprotected.
    cmpa #$D7
    beq fprot_ok
    cmpa #$C7
    bne bad
fprot_ok:
    ldaa $2105
    anda #$C0
    cmpa #$C0
    bne bad
    clrb
    rts
bad:
    ldab #1
    rts

select_bank:
    ldaa PAGE
    staa $2030
    eora #$3F
    lsra
    lsra
    anda #3
    staa $2103
    rts

command:
    ; X=aligned target, D=data, CMD=20/40. Preserve X, clobber Y/D.
    std DATA
    ldaa $2105
    anda #$C0
    cmpa #$C0
    bne fatal
    ldaa #$55
    staa $203F
    ldaa #$AA
    staa $203F
    ldaa #$30
    staa $2105
    ldd DATA
    std 0,x
    ldaa CMD
    staa $2106
    ldaa #$80
    staa $2105
    nop
    nop
    nop
    nop
    nop
    ldy #$FFFF
busy:
    ldaa $2105
    bita #$40
    bne completed
    dey
    bne busy
fatal:
    ; NEVER return to Flash with an unfinished operation. Stop in RAM.
    ; Deliberately invalid COP service requests reset (preflight requires COP).
    ldaa #$EE
    staa FAULT
    clr $203F
halt:
    bra halt
completed:
    anda #$30
    bne bad
    clrb
    rts

restore:
    pula
    staa $2103
    pula
    staa $2030
    puly
    pulx
    pulc
    rtc
erase_code_end:

org $1A00
program_entry:
    pshc
    sei
    pshx
    pshy
    ldaa $2030
    psha
    ldaa $2103
    psha
    stab PAGE
    jsr preflight
    cmpb #0
    lbne program_fail
    ldab 10,sp
    lbeq program_fail
    cmpb #13
    lbhi program_fail
    stab COUNT
    ldx 11,sp
    ldaa PAGE
    bne banked
    ; Fixed page zero is allowed ONLY for the loader's two completion words.
    cmpb #1
    lbne program_fail
    cpx #$DFFC
    beq fixed_ok
    cpx #$DFFE
    lbne program_fail
fixed_ok:
    tfr x,d
    subd #$4000
    tfr d,x
    ldaa #$3F
    staa PAGE
    ldd #$A000
    bra program_limit
banked:
    cmpa #$38
    bcs program_fail
    cmpa #$3F
    bhi program_fail
    ldd #$C000
    ldaa PAGE
    cmpa #$3F
    bne bank_full
    ldd #$9FFC
    bra program_limit
bank_full:
    ldd #$C000
program_limit:
    std LIMIT
    cpx #$8000
    bcs program_fail
    tfr x,d
    bitb #1
    bne program_fail
    ; Check entire span before any write; maximum count prevents overflow.
    ldab COUNT
    clra
    asld
    std DATA
    tfr x,d
    addd DATA
    bcs program_fail
    cpd LIMIT
    bhi program_fail
    jsr select_bank
    ldaa #$20
    staa CMD
    ldy #$1780
program_word:
    ldd 0,y
    cpd 0,x
    beq word_done
    ; Require erased destination; never attempt a second programming pulse.
    ldd 0,x
    cpd #$FFFF
    bne program_fail
    ldd 0,y
    pshy
    jsr command
    puly
    cmpb #0
    bne program_fail
    ldd 0,y
    cpd 0,x
    bne program_fail
word_done:
    leax 2,x
    leay 2,y
    dec COUNT
    bne program_word
    clrb
    jmp restore
program_fail:
    ldab #1
    jmp restore
program_code_end:
