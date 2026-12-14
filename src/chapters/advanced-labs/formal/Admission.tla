------------------------------- MODULE Admission -------------------------------
EXTENDS TLC, FiniteSets

CONSTANT Broken
VARIABLES phase, checked, admitted, owned, settled

vars == <<phase, checked, admitted, owned, settled>>
Job == "job"
Init == /\ phase = "open"
        /\ checked = FALSE
        /\ admitted = {}
        /\ owned = {}
        /\ settled = {}

CheckOpen == /\ phase = "open"
             /\ ~checked /\ Job \notin admitted
             /\ checked' = TRUE
             /\ UNCHANGED <<phase, admitted, owned, settled>>

Admit == /\ checked
         /\ (Broken \/ phase = "open")
         /\ checked' = FALSE
         /\ admitted' = admitted \cup {Job}
         /\ owned' = owned \cup {Job}
         /\ UNCHANGED <<phase, settled>>

Close == /\ phase = "open"
         /\ phase' = "draining"
         /\ UNCHANGED <<checked, admitted, owned, settled>>

Work == /\ Job \in owned
        /\ owned' = owned \ {Job}
        /\ settled' = settled \cup {Job}
        /\ UNCHANGED <<phase, checked, admitted>>

Stop == /\ phase = "draining" /\ owned = {}
        /\ phase' = "stopped"
        /\ UNCHANGED <<checked, admitted, owned, settled>>

Next == CheckOpen \/ Admit \/ Close \/ Work \/ Stop
Spec == Init /\ [][Next]_vars /\ WF_vars(Work) /\ WF_vars(Stop)
Conservation == admitted = (owned \cup settled) /\ (owned \cap settled) = {}
StoppedIsSettled == phase = "stopped" => owned = {} /\ admitted = settled
EventuallyDrain == (phase = "draining") ~> (phase = "stopped")
==============================================================================
