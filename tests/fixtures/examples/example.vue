<script setup lang="ts">
import { ref } from 'yuri-ui';
import SongItem from './song_item.vue';

const songs = ref([{ id: 1, title: 'A', liked: false }]);
const current = ref(1);

function select(id: number): void {
  current.value = id;
}

function toggleLike(id: number): void {
  songs.value = songs.value.map((song) => song.id === id ? { ...song, liked: !song.liked } : song);
}
</script>

<template>
  <VBox class="gap-2">
    <SongItem v-for="song in songs" :key="song.id" :title="song.title" @toggle="select(song.id)" />
    <Button @click="toggleLike(1)">收藏</Button>
  </VBox>
</template>
